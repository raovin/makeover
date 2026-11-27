using System.Diagnostics;
using System.Runtime.InteropServices;
using MacMakeover.Shell;

namespace MacMakeover.Dock;

internal static class AppWindowActivationTests
{
    internal static int Run()
    {
        try { TestIdentity(); TestOutlookFallback(); TestActivationAsync().GetAwaiter().GetResult(); return 0; }
        catch (Exception exception) { Console.Error.WriteLine(exception); return 1; }
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private static void TestIdentity()
    {
        var chrome = new AppWindowTarget("Chrome", ["chrome"], @"C:\Apps\Chrome\chrome.exe");
        Check(chrome.Matches(new(1, 1, "CHROME", @"C:\Apps\Chrome\chrome.exe", null)), "Exact executable must match.");
        Check(!chrome.Matches(new(1, 1, "chrome", @"C:\Apps\BrowserOS\chrome.exe", null)), "BrowserOS must not match Chrome.");
        Check(!chrome.Matches(new(1, 1, "chrome", null, null)), "Unreadable executable must not weaken an exact identity.");
        var packaged = new AppWindowTarget("Package", ["olk"], @"C:\WindowsApps\OldVersion\olk.exe", "Package_family!App");
        Check(packaged.Matches(new(1, 1, "olk", @"C:\WindowsApps\NewVersion\olk.exe", "Package_family!App")), "Package update must retain identity.");
        Check(!packaged.Matches(new(1, 1, "olk", packaged.ExecutablePath, "Other_family!App")), "Different package must not match an old path.");
        Check(!packaged.Matches(new(1, 1, "olk", packaged.ExecutablePath, null)), "Missing package identity must not fall back to a shared process name.");
    }

    private static void TestOutlookFallback()
    {
        const string appId = "Microsoft.OutlookForWindows_8wekyb3d8bbwe!Microsoft.OutlookforWindows";
        var current = new PinnedApp { Name = "Outlook", Patterns = [], ProcessNames = ["olk"], AppId = appId };
        var migrated = PinnedApp.CreateUserPin(new UserDockPin("Outlook", "olk",
            @"C:\Program Files\WindowsApps\Microsoft.OutlookForWindows_1.2026.818.100_x64__8wekyb3d8bbwe\olk.exe"), [current]);
        Check(migrated?.CreateLaunchStartInfo()?.FileName == $"shell:AppsFolder\\{appId}", "Stale saved Outlook path must use existing package fallback.");
    }

    private static async Task TestActivationAsync()
    {
        var target = new AppWindowTarget("Probe", ["probe"]);
        var first = new AppWindow((IntPtr)101, 1, "Front", false);
        var second = new AppWindow((IntPtr)102, 1, "Back", false);
        var launches = 0;
        bool Launch() { launches++; return true; }
        var budget = TimeSpan.FromMilliseconds(90);
        var backend = new FakeBackend([first, second]);
        var result = await AppWindowActivation.ActivateCoreAsync(target, backend, Launch, budget);
        Check(result.Outcome == ActivationOutcome.Activated && result.Window == first.Handle && launches == 0,
            "Frontmost matching window must be selected without a launch.");

        backend = new([first]) { Popup = (IntPtr)103 };
        result = await AppWindowActivation.ActivateCoreAsync(target, backend, Launch, budget);
        Check(result.Window == backend.Popup && result.Outcome == ActivationOutcome.Activated, "Modal popup must receive foreground.");

        backend = new([first]) { DisabledWindow = first.Handle, Foreground = first.Handle };
        result = await AppWindowActivation.ActivateCoreAsync(target, backend, Launch, budget);
        Check(result.Outcome == ActivationOutcome.ForegroundDenied && backend.RequestCount == 0 && launches == 0,
            "A disabled modal owner that still has foreground cannot count as successful activation.");

        backend = new([first]) { DisabledWindow = first.Handle, Foreground = first.Handle, DelayedPopup = (IntPtr)103 };
        result = await AppWindowActivation.ActivateCoreAsync(target, backend, Launch, budget);
        Check(result.Outcome == ActivationOutcome.Activated && result.Window == (IntPtr)103 && backend.RequestCount == 1 && launches == 0,
            "A modal appearing after its owner is disabled must receive one foreground request.");

        backend = new([first]) { Minimized = true, CompleteRestore = true };
        result = await AppWindowActivation.ActivateCoreAsync(target, backend, Launch, budget);
        Check(result.Outcome == ActivationOutcome.Activated && backend.RestoreCount == 1, "Minimized window must be restored.");

        backend = new([first]) { Minimized = true };
        result = await AppWindowActivation.ActivateCoreAsync(target, backend, Launch, budget);
        Check(result.Outcome == ActivationOutcome.RestoreFailed && launches == 0 && backend.RequestCount == 0,
            "Failed restore must neither launch nor steal focus from a hidden window.");

        backend = new([first]) { AcceptForeground = false };
        result = await AppWindowActivation.ActivateCoreAsync(target, backend, Launch, budget);
        Check(result.Outcome == ActivationOutcome.ForegroundDenied && launches == 0 && backend.RequestCount == 1,
            "Foreground ownership, not request acceptance, determines success; failure must not launch.");

        backend = new([first, second]) { StaleHandle = first.Handle };
        result = await AppWindowActivation.ActivateCoreAsync(target, backend, Launch, budget);
        Check(result.Outcome == ActivationOutcome.Activated && result.Window == second.Handle, "A stale first handle must not hide another live window.");

        backend = new([first]) { StaleHandle = first.Handle };
        result = await AppWindowActivation.ActivateCoreAsync(target, backend, Launch, budget);
        Check(result.Outcome == ActivationOutcome.WindowGone && launches == 0, "Disappeared candidates must not trigger a duplicate launch.");

        backend = new([first]) { ReusedProcessId = 999 };
        result = await AppWindowActivation.ActivateCandidatesAsync([first], backend, Stopwatch.StartNew(), budget, CancellationToken.None);
        Check(result.Outcome == ActivationOutcome.WindowGone && backend.RequestCount == 0,
            "A saved menu HWND reused by another process must not receive activation.");

        backend = new([]);
        result = await AppWindowActivation.ActivateCoreAsync(target, backend, null, budget);
        Check(result.Outcome == ActivationOutcome.NoWindow && launches == 0, "Tray activation cannot launch.");
        result = await AppWindowActivation.ActivateCoreAsync(target, backend, Launch, budget);
        Check(result.Outcome == ActivationOutcome.LaunchRequested && launches == 1, "Missing application may request one launch.");
        result = await AppWindowActivation.ActivateCoreAsync(target, backend, () => false, budget);
        Check(result.Outcome == ActivationOutcome.LaunchFailed, "Rejected shell launch must be reported.");

        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        result = await AppWindowActivation.ActivateCoreAsync(target, new FakeBackend([first]), Launch, budget, cancelled.Token);
        Check(result.Outcome == ActivationOutcome.Cancelled && launches == 1, "Teardown must cancel before a launch.");

        using var release = new ManualResetEventSlim();
        backend = new([]) { DiscoveryGate = release };
        try
        {
            result = await AppWindowActivation.ActivateCoreAsync(target, backend, Launch, budget);
            Check(result.Outcome == ActivationOutcome.DiscoveryFailed && launches == 1, "Timed-out discovery must not be mistaken for no window.");
        }
        finally { release.Set(); }
    }

    private sealed class FakeBackend(IReadOnlyList<AppWindow> windows) : IAppWindowBackend
    {
        internal bool Minimized, CompleteRestore;
        internal bool AcceptForeground = true;
        internal IntPtr Popup, StaleHandle, DisabledWindow, DelayedPopup;
        internal int RestoreCount, RequestCount;
        private int _popupReads;
        internal uint? ReusedProcessId;
        internal ManualResetEventSlim? DiscoveryGate;
        public IReadOnlyList<AppWindow> FindWindows(AppWindowTarget target) { DiscoveryGate?.Wait(); return windows; }
        public bool IsCurrent(AppWindow window) => window.Handle != StaleHandle &&
            (ReusedProcessId is null || ReusedProcessId == window.ProcessId);
        public IntPtr ActivePopup(AppWindow window)
        {
            if (DelayedPopup != IntPtr.Zero && ++_popupReads >= 3) return DelayedPopup;
            return Popup == IntPtr.Zero ? window.Handle : Popup;
        }
        public bool IsEnabled(IntPtr window) => window != DisabledWindow;
        public bool IsMinimized(IntPtr window) => Minimized;
        public void Restore(IntPtr window) { RestoreCount++; if (CompleteRestore) Minimized = false; }
        public void RequestForeground(IntPtr window) { RequestCount++; if (AcceptForeground) Foreground = window; }
        public IntPtr Foreground { get; set; }
    }

    // Explicit opt-in: only test-owned windows are shown/activated, and only the test's
    // hung child process is terminated. Never enumerate and activate arbitrary desktop apps.
    internal static int RunWindowTests(bool interactive = false)
    {
        var exitCode = 0;
        using var host = ProbeForm("Activation test root");
        async void RunTests(object? sender, EventArgs args)
        {
            try
            {
                await TestWindowsAsync(host);
                if (interactive) await TestNoActivateClickAsync(host);
            }
            catch (Exception exception) { Console.Error.WriteLine(exception); exitCode = 1; }
            finally { host.Close(); }
        }
        if (interactive)
        {
            host.Text = "Vesper controlled activation test";
            host.StartPosition = FormStartPosition.CenterScreen;
            host.Size = new(460, 180);
            var start = new Button { Text = "Run window activation tests", Dock = DockStyle.Fill };
            start.Click += (sender, args) => { start.Enabled = false; RunTests(sender, args); };
            host.Controls.Add(start);
        }
        else host.Shown += RunTests;
        Application.Run(host);
        return exitCode;
    }

    private static Form ProbeForm(string title) => new()
    {
        Text = title, StartPosition = FormStartPosition.Manual, Location = new(-30000, -30000),
        Size = new(300, 180), ShowInTaskbar = true
    };

    private static async Task TestWindowsAsync(Form host)
    {
        // The harness is started with a hidden console/window style. Override that startup
        // hint for this offscreen test form before exercising visibility classification.
        NativeMethods.ShowWindow(host.Handle, 5);
        await Task.Delay(50);
        using var process = Process.GetCurrentProcess();
        var target = new AppWindowTarget("Controlled activation probe", [process.ProcessName], Environment.ProcessPath);
        using var hidden = ProbeForm("Hidden helper");
        _ = hidden.Handle;
        using var tool = ProbeForm("Tool helper");
        tool.ShowInTaskbar = false;
        tool.FormBorderStyle = FormBorderStyle.FixedToolWindow;
        tool.Show(host);
        var windows = AppWindowActivation.FindWindows(target);
        Check(windows.Any(window => window.Handle == host.Handle) &&
              windows.All(window => window.Handle != hidden.Handle && window.Handle != tool.Handle),
            $"Native discovery must select real windows and reject hidden/tool helpers. Root={host.Handle}, windows={string.Join(',', windows.Select(window => window.Handle))}");
        var explorer = target with { ExplorerFoldersOnly = true };
        Check(AppWindowActivation.FindWindows(explorer).Count == 0, "Explorer filtering must reject a non-folder class.");
        var original = windows.Single(window => window.Handle == host.Handle);
        var recycled = original with { ProcessId = original.ProcessId + 1 };
        var recycledResult = await AppWindowActivation.ActivateWindowsAsync(new[] { recycled }, "Recycled owner probe");
        Check(recycledResult.Outcome == ActivationOutcome.WindowGone,
            "Native validation must reject the same HWND when its captured process ownership differs.");
        tool.Hide();

        using var second = ProbeForm("Second application window");
        second.Show();
        var result = await AppWindowActivation.ActivateWindowsAsync([host.Handle], "Controlled probe");
        Check(result.Outcome == ActivationOutcome.Activated && new NativeAppWindowBackend().Foreground == host.Handle,
            "Native activation must verify the requested window actually owns foreground.");
        windows = AppWindowActivation.FindWindows(target);
        Check(windows[0].Handle == host.Handle, "Discovery order must follow frontmost matching window.");

        host.WindowState = FormWindowState.Minimized;
        await Task.Delay(75);
        result = await AppWindowActivation.ActivateWindowsAsync([host.Handle], "Minimized probe");
        Check(result.Outcome == ActivationOutcome.Activated && host.WindowState != FormWindowState.Minimized &&
              new NativeAppWindowBackend().Foreground == host.Handle, "Native restore must become foreground.");

        using (var modal = ProbeForm("Modal dialog"))
        {
            ActivationResult? modalResult = null;
            Exception? modalFailure = null;
            modal.Shown += async (_, _) =>
            {
                try
                {
                    modalResult = await AppWindowActivation.ActivateWindowsAsync([host.Handle], "Modal probe");
                    Check(modalResult.Window == modal.Handle && new NativeAppWindowBackend().Foreground == modal.Handle,
                        $"Foreground must belong to the actual modal dialog. Outcome={modalResult.Outcome}, selected={modalResult.Window}, modal={modal.Handle}, foreground={new NativeAppWindowBackend().Foreground}");
                }
                catch (Exception exception) { modalFailure = exception; }
                finally { modal.Close(); }
            };
            modal.ShowDialog(host);
            if (modalFailure is not null) throw modalFailure;
            Check(modalResult?.Outcome == ActivationOutcome.Activated && modalResult.Window != host.Handle,
                "Owned modal dialog must receive activation through its parent.");
        }
        var stale = second.Handle;
        second.Close();
        result = await AppWindowActivation.ActivateWindowsAsync([stale], "Closed probe");
        Check(result.Outcome == ActivationOutcome.WindowGone, "Destroyed HWND must fail safely.");

        using var hung = Process.Start(new ProcessStartInfo(Environment.ProcessPath!, "--activation-hung-probe") { UseShellExecute = false })!;
        try
        {
            var wait = Stopwatch.StartNew();
            IntPtr hungWindow = IntPtr.Zero;
            while (wait.Elapsed < TimeSpan.FromSeconds(5))
            {
                hung.Refresh();
                hungWindow = hung.MainWindowHandle;
                if (hungWindow != IntPtr.Zero) break;
                await Task.Delay(25);
            }
            Check(hungWindow != IntPtr.Zero, "Hung probe failed to start.");
            await Task.Delay(350);
            await AppWindowActivation.ActivateWindowsAsync([host.Handle], "Probe host");
            var launchCount = 0;
            var candidate = NativeAppWindowBackend.CaptureWindow(hungWindow)!;
            // Select exactly the disposable child's handle; no unrelated process is targeted.
            result = await AppWindowActivation.ActivateCoreAsync(target,
                new SingleWindowBackend(candidate), () => { launchCount++; return true; }, TimeSpan.FromSeconds(2));
            Check(!result.Succeeded && launchCount == 0 && result.ElapsedMilliseconds < 2300,
                "Hung target must fail within the deadline without a launch.");
        }
        finally { if (!hung.HasExited) hung.Kill(); hung.WaitForExit(3000); }
    }

    private sealed class SingleWindowBackend(AppWindow window) : IAppWindowBackend
    {
        private readonly NativeAppWindowBackend _native = new();
        public IReadOnlyList<AppWindow> FindWindows(AppWindowTarget target) => [window];
        public bool IsCurrent(AppWindow candidate) => _native.IsCurrent(candidate);
        public IntPtr ActivePopup(AppWindow candidate) => _native.ActivePopup(candidate);
        public bool IsEnabled(IntPtr handle) => _native.IsEnabled(handle);
        public bool IsMinimized(IntPtr handle) => _native.IsMinimized(handle);
        public void Restore(IntPtr handle) => _native.Restore(handle);
        public void RequestForeground(IntPtr handle) => _native.RequestForeground(handle);
        public IntPtr Foreground => _native.Foreground;
    }

    private static async Task TestNoActivateClickAsync(Form host)
    {
        var suffix = Guid.NewGuid().ToString("N");
        var targetPath = Path.Combine(AppContext.BaseDirectory, $"ActivationTarget-{suffix}.exe");
        var otherPath = Path.Combine(AppContext.BaseDirectory, $"ActivationOther-{suffix}.exe");
        Process? targetProcess = null, otherProcess = null;
        try
        {
            File.Copy(Environment.ProcessPath!, targetPath);
            File.Copy(Environment.ProcessPath!, otherPath);
            targetProcess = Process.Start(new ProcessStartInfo(targetPath, "--activation-target-probe") { UseShellExecute = false });
            otherProcess = Process.Start(new ProcessStartInfo(otherPath, "--activation-other-probe") { UseShellExecute = false });
            Check(targetProcess is not null && otherProcess is not null, "Controlled click probes must start.");
            var targetHandle = await WaitForWindowAsync(targetProcess!);
            var otherHandle = await WaitForWindowAsync(otherProcess!);
            var targetIdentity = new AppWindowTarget("Controlled target", [Path.GetFileNameWithoutExtension(targetPath)], targetPath);
            var targetWindow = NativeAppWindowBackend.CaptureWindow(targetHandle)!;
            // The user establishes foreground by clicking the labelled other-process window.
            // Background test setup cannot reliably request that privilege itself. The actual
            // no-activate click still has to preserve that foreground until MouseUp below.
            ShowWindowAsync(targetHandle, 6);
            host.Hide();
            using var surface = new NoActivateClickProbe();
            var completed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var clicked = false;
            surface.MouseUp += async (_, args) =>
            {
                if (clicked || args.Button != MouseButtons.Left) return;
                clicked = true;
                try
                {
                    var native = new NativeAppWindowBackend();
                    Check(native.Foreground == otherHandle, "The no-activate surface must preserve the other app's foreground until the click is handled.");
                    Check(native.IsMinimized(targetHandle), "The controlled target must be minimized before the no-activate click restores it.");
                    var launched = 0;
                    var result = await AppWindowActivation.ActivateAsync(targetIdentity, () => { launched++; return false; });
                    Check(result.Outcome == ActivationOutcome.Activated && result.Window == targetHandle &&
                          native.Foreground == targetHandle && !native.IsMinimized(targetHandle) && launched == 0,
                        $"No-activate click must restore the exact other-process target without launching. Outcome={result.Outcome}");
                    Check(AppWindowActivation.FindWindows(targetIdentity).Count == 1 && native.IsCurrent(targetWindow),
                        "Controlled target must remain a single original window after the click.");
                    completed.TrySetResult();
                }
                catch (Exception exception) { completed.TrySetException(exception); }
                finally { surface.Close(); }
            };
            surface.FormClosed += (_, _) => completed.TrySetException(new InvalidOperationException("Controlled click test closed before completion."));
            surface.Show();
            await completed.Task;
        }
        finally
        {
            foreach (var process in new[] { targetProcess, otherProcess })
            {
                if (process is null) continue;
                try { if (!process.HasExited) { process.Kill(); process.WaitForExit(3000); } }
                finally { process.Dispose(); }
            }
            File.Delete(targetPath);
            File.Delete(otherPath);
        }
    }

    private static async Task<IntPtr> WaitForWindowAsync(Process process)
    {
        var wait = Stopwatch.StartNew();
        while (wait.Elapsed < TimeSpan.FromSeconds(5))
        {
            process.Refresh();
            if (process.MainWindowHandle != IntPtr.Zero) return process.MainWindowHandle;
            if (process.HasExited) break;
            await Task.Delay(25);
        }
        throw new InvalidOperationException("Controlled probe did not create a window.");
    }

    private sealed class NoActivateClickProbe : Form
    {
        internal NoActivateClickProbe()
        {
            Text = "Vesper no-activate click test";
            Size = new(500, 130);
            StartPosition = FormStartPosition.Manual;
            var work = Screen.PrimaryScreen!.WorkingArea;
            Location = new(work.Left + (work.Width - Width) / 2, work.Bottom - Height - 80);
            // The test surface is taskbar-listed so the desktop test driver can discover
            // and click it. Production Dock additionally uses WS_EX_TOOLWINDOW; the input
            // behavior under test remains WS_EX_NOACTIVATE plus MA_NOACTIVATE.
            FormBorderStyle = FormBorderStyle.FixedSingle;
            ShowInTaskbar = true;
            TopMost = true;
        }
        protected override bool ShowWithoutActivation => true;
        protected override CreateParams CreateParams
        {
            get
            {
                var value = base.CreateParams;
                value.ExStyle = (value.ExStyle & ~0x80) | 0x08000000;
                return value;
            }
        }
        protected override void WndProc(ref Message message)
        {
            if (message.Msg == 0x21) { message.Result = (IntPtr)3; return; }
            base.WndProc(ref message);
        }
        protected override void OnPaint(PaintEventArgs args)
        {
            base.OnPaint(args);
            TextRenderer.DrawText(args.Graphics, "STEP 2\nAfter clicking Step 1, click here to restore the test app.", Font,
                ClientRectangle, ForeColor, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.WordBreak);
        }
    }

    [DllImport("user32.dll")] private static extern bool ShowWindowAsync(IntPtr window, int command);

    internal static bool TryRunProbe(string[] args)
    {
        if (args.Contains("--activation-target-probe") || args.Contains("--activation-other-probe"))
        {
            ApplicationConfiguration.Initialize();
            var isOther = args.Contains("--activation-other-probe");
            using var target = ProbeForm(isOther ? "Vesper controlled other app - Step 1" : "Vesper controlled target");
            target.StartPosition = FormStartPosition.CenterScreen;
            using var instructionFont = new Font(SystemFonts.MessageBoxFont!.FontFamily, 16);
            if (isOther)
            {
                target.Size = new(540, 240);
                target.Controls.Add(new Label
                {
                    Text = "STEP 1\nClick inside this window once.\nThen click the Step 2 panel below.",
                    Dock = DockStyle.Fill,
                    TextAlign = ContentAlignment.MiddleCenter,
                    Font = instructionFont
                });
            }
            Application.Run(target);
            return true;
        }
        if (!args.Contains("--activation-hung-probe")) return false;
        ApplicationConfiguration.Initialize();
        using var probe = ProbeForm("Hung activation probe");
        using var timer = new System.Windows.Forms.Timer { Interval = 150 };
        timer.Tick += (_, _) => { timer.Stop(); Thread.Sleep(Timeout.Infinite); };
        probe.Shown += (_, _) => timer.Start();
        Application.Run(probe);
        return true;
    }
}
