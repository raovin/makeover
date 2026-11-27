using Microsoft.Win32;
using MacMakeover.Shell;

namespace MacMakeover.Dock;

internal sealed class DockContext : ApplicationContext, IDockModeSurfaces
{
    private readonly bool _preview;
    private readonly bool _previewAll;
    private readonly bool _previewHover;
    private readonly List<DockForm> _forms = [];
    private readonly List<WorkAreaGapForm> _gapForms = [];
    private readonly System.Windows.Forms.Timer _taskbarGuard = new() { Interval = 1500 };
    private readonly DockModeRecoveryTimer _modeRecovery;
    private readonly System.Windows.Forms.Timer _displayRebuildTimer = new()
    {
        Interval = DockDisplayRebuildPolicy.DebounceMilliseconds
    };
    private readonly RegisteredWaitHandle _exitRegistration;
    private readonly DockExitRequestState _exitRequest = new();
    private readonly ShellDispatcher _dispatcher;
    private readonly DockModeController _mode;
    private readonly DockModeServer? _server;
    private readonly CancellationTokenSource _shutdown = new();
    private bool _removingSurfaces;
    private volatile bool _exiting;
    private bool _rebuildPending;
    private bool _rebuilding;
    private string _rebuildReason = "shell-change";

    public DockContext(bool preview, bool previewAll, bool previewHover, EventWaitHandle exit)
    {
        _preview = preview;
        _previewAll = previewAll;
        _previewHover = previewHover;
        // This hidden top-level HWND lives until the context exits, even while no Dock forms exist.
        _dispatcher = new ShellDispatcher(() => ScheduleDisplayRebuild("explorer-taskbar-created"));
        _ = _dispatcher.Handle;
        _mode = new DockModeController(this, trace: DockModeDiagnostics.Record);
        _modeRecovery = new DockModeRecoveryTimer(_mode);
        _taskbarGuard.Tick += (_, _) => MaintainShellSurfaces();
        _displayRebuildTimer.Tick += async (_, _) => await RebuildAfterDisplayChangeAsync();
        SystemEvents.DisplaySettingsChanged += OnDisplayChanged;
        _exitRegistration = ThreadPool.RegisterWaitForSingleObject(exit, (_, _) =>
        {
            _exitRequest.Request();
            Post(DispatchPendingExit);
        }, null, Timeout.Infinite, true);
        if (!preview) _server = new DockModeServer(() => _mode.Status, DispatchModeAsync);
        Post(async () =>
        {
            if (_preview) { PrepareDock(); ShowDockAndReserve(); }
            else
            {
                await _mode.SetModeAsync(DockMode.Dock, "startup");
                _modeRecovery.AfterTransition();
            }
            DispatchPendingExit();
        });
    }

    private void Post(Action action)
    {
        if (_exiting) return;
        try { _dispatcher.BeginInvoke(action); }
        catch (InvalidOperationException) { }
    }

    private Task<DockModeStatus> DispatchModeAsync(DockMode mode)
    {
        if (_exiting) return Task.FromResult(new DockModeStatus(DockMode.NativeTaskbar, false, "Dock is shutting down."));
        var completion = new TaskCompletionSource<DockModeStatus>(TaskCreationOptions.RunContinuationsAsynchronously);
        var registration = _shutdown.Token.Register(() => completion.TrySetResult(
            new(DockMode.NativeTaskbar, false, "Dock is shutting down.")));
        Post(async () =>
        {
            try
            {
                _modeRecovery.BeforeCommand(mode);
                completion.TrySetResult(await _mode.SetModeAsync(mode));
                _modeRecovery.AfterTransition();
            }
            catch (Exception exception) { completion.TrySetResult(_mode.Status with { Error = exception.Message }); }
            finally { registration.Dispose(); }
        });
        return completion.Task;
    }

    private void OnDisplayChanged(object? sender, EventArgs e) => Post(() => ScheduleDisplayRebuild("display-change"));

    private void ScheduleDisplayRebuild(string? reason = null)
    {
        if (_exiting) return;
        if (reason is not null) _rebuildReason = reason;
        _rebuildPending = true;
        _displayRebuildTimer.Stop();
        _displayRebuildTimer.Start();
    }

    private async Task RebuildAfterDisplayChangeAsync()
    {
        _displayRebuildTimer.Stop();
        if (_exiting || !_rebuildPending || _rebuilding) return;
        _rebuildPending = false;
        _rebuilding = true;
        try
        {
            if (_preview)
            {
                RemoveDock();
                PrepareDock();
                ShowDockAndReserve();
            }
            else
            {
                await _mode.ReconcileAsync(_rebuildReason);
                _modeRecovery.AfterTransition();
            }
        }
        finally
        {
            _rebuilding = false;
            if (_rebuildPending && !_exiting) ScheduleDisplayRebuild();
            DispatchPendingExit();
        }
    }

    private void DispatchPendingExit()
    {
        if (!_exiting && _exitRequest.TryConsume()) ExitThread();
    }

    public void PrepareDock()
    {
        var apps = PinnedApp.Load();
        var screens = _preview && !_previewAll
            ? Screen.AllScreens.Where(screen => screen.Primary)
            : Screen.AllScreens.AsEnumerable();
        foreach (var screen in screens)
        {
            if (!_preview) _gapForms.Add(new WorkAreaGapForm(screen));
            var form = new DockForm(screen, apps, _preview, _previewHover);
            form.FormClosed += (_, _) =>
            {
                _forms.Remove(form);
                if (!_removingSurfaces && !_exiting && _forms.Count == 0) ExitThread();
            };
            _forms.Add(form);
        }
    }

    public void ShowDockAndReserve()
    {
        foreach (var gap in _gapForms) gap.Show();
        foreach (var form in _forms) form.Show();
    }

    public bool ReservationsReady => _gapForms.Count == Screen.AllScreens.Length &&
        _gapForms.All(gap => gap.ReservationReady);
    public string ReservationDiagnostics => string.Join("; ", _gapForms.Select(gap => gap.ReservationDiagnostics));

    public void StopGuard() => _taskbarGuard.Stop();
    public void StartGuard() => _taskbarGuard.Start();

    public void RemoveDock()
    {
        _removingSurfaces = true;
        var errors = new List<Exception>();
        void Cleanup(Action operation)
        {
            try { operation(); }
            catch (Exception exception) { errors.Add(exception); }
        }
        try
        {
            // Menus are disposed with their Dock owner before taskbars are revealed.
            foreach (var form in _forms.ToArray())
            {
                if (!form.IsDisposed) Cleanup(form.Close);
                if (!form.IsDisposed) Cleanup(form.Dispose);
            }
            _forms.Clear();
            foreach (var gap in _gapForms.ToArray())
            {
                Cleanup(gap.ReleaseAppBarForDisplayRebuild);
                if (!gap.IsDisposed) Cleanup(gap.Close);
                if (!gap.IsDisposed) Cleanup(gap.Dispose);
            }
            _gapForms.Clear();
        }
        finally { _removingSurfaces = false; }
        if (errors.Count != 0) throw new AggregateException("Some Dock surfaces could not be released.", errors);
    }

    public void HideNativeTaskbars() => SetNativeTaskbarsVisible(false);
    public void ShowNativeTaskbars() => SetNativeTaskbarsVisible(true);

    private static void SetNativeTaskbarsVisible(bool visible)
    {
        NativeMethods.EnumWindows((window, _) =>
        {
            // Re-enumerate and validate current-session Explorer ownership on every transition.
            if (NativeTaskbarIdentity.IsCurrentExplorerTaskbar(window) &&
                NativeMethods.IsWindowVisible(window) != visible)
                NativeMethods.ShowWindow(window, visible ? NativeMethods.SwShow : NativeMethods.SwHide);
            return true;
        }, IntPtr.Zero);
    }

    private void MaintainShellSurfaces()
    {
        if (_exiting || _mode.Status is not { Mode: DockMode.Dock, Transitioning: false }) return;
        HideNativeTaskbars();
        foreach (var gap in _gapForms) gap.EnsureReserved();
        foreach (var form in _forms) form.EnsureVisible();
    }

    protected override void ExitThreadCore()
    {
        if (_exiting) return;
        _exiting = true;
        _modeRecovery.Dispose();
        _shutdown.Cancel();
        SystemEvents.DisplaySettingsChanged -= OnDisplayChanged;
        _exitRegistration.Unregister(null);
        _server?.Dispose();
        if (_preview) RemoveDock();
        else _mode.Shutdown();
        DockIconLoader.DisposeShared();
        _taskbarGuard.Dispose();
        _displayRebuildTimer.Stop();
        _displayRebuildTimer.Dispose();
        _dispatcher.Dispose();
        base.ExitThreadCore();
    }

    private sealed class ShellDispatcher : Form
    {
        private readonly uint _taskbarCreated = NativeMethods.RegisterWindowMessage("TaskbarCreated");
        private readonly Action _shellChanged;
        internal ShellDispatcher(Action shellChanged)
        {
            _shellChanged = shellChanged;
            ShowInTaskbar = false;
            FormBorderStyle = FormBorderStyle.None;
        }
        protected override CreateParams CreateParams
        {
            get
            {
                var cp = base.CreateParams;
                cp.ExStyle |= NativeMethods.WsExToolWindow | NativeMethods.WsExNoActivate;
                return cp;
            }
        }
        protected override void WndProc(ref Message message)
        {
            if ((uint)message.Msg == _taskbarCreated) _shellChanged();
            base.WndProc(ref message);
        }
    }
}
