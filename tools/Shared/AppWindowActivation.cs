using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using Microsoft.Win32.SafeHandles;

namespace MacMakeover.Shell;

internal sealed record AppWindowTarget(string Name, string[] ProcessNames,
    string? ExecutablePath = null, string? AppUserModelId = null, bool ExplorerFoldersOnly = false)
{
    internal bool Matches(AppProcessIdentity process)
    {
        // A package identity survives versioned WindowsApps paths. Never fall back to a
        // shared process name when a package or executable identity was supplied.
        if (!string.IsNullOrWhiteSpace(AppUserModelId))
            return string.Equals(AppUserModelId, process.AppUserModelId, StringComparison.OrdinalIgnoreCase);
        if (!ProcessNames.Contains(process.Name, StringComparer.OrdinalIgnoreCase)) return false;
        var expected = NormalizePath(ExecutablePath);
        return expected is null || string.Equals(expected, NormalizePath(process.Path), StringComparison.OrdinalIgnoreCase);
    }

    private static string? NormalizePath(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        try { return Path.GetFullPath(Environment.ExpandEnvironmentVariables(value.Trim().Trim('"'))); }
        catch (Exception exception) when (exception is ArgumentException or IOException or NotSupportedException)
        { return value; }
    }
}

internal sealed record AppProcessIdentity(int Id, int SessionId, string Name, string? Path, string? AppUserModelId);
internal sealed record AppWindow(IntPtr Handle, uint ProcessId, string Title, bool IsMinimized);
internal enum ActivationOutcome { NoWindow, Activated, WindowGone, RestoreFailed, ForegroundDenied, LaunchRequested, LaunchFailed, Cancelled, DiscoveryFailed }
internal sealed record ActivationResult(ActivationOutcome Outcome, IntPtr Window, long ElapsedMilliseconds)
{
    internal bool Succeeded => Outcome is ActivationOutcome.Activated or ActivationOutcome.LaunchRequested;
}

// The adapter makes timing and failures testable without manipulating the user's desktop.
internal interface IAppWindowBackend
{
    IReadOnlyList<AppWindow> FindWindows(AppWindowTarget target);
    bool IsCurrent(AppWindow window);
    IntPtr ActivePopup(AppWindow window);
    bool IsEnabled(IntPtr window);
    bool IsMinimized(IntPtr window);
    void Restore(IntPtr window);
    void RequestForeground(IntPtr window);
    IntPtr Foreground { get; }
}

internal static class AppWindowActivation
{
    private static readonly IAppWindowBackend Native = new NativeAppWindowBackend();
    private static readonly TimeSpan ActivationBudget = TimeSpan.FromSeconds(2);

    internal static IReadOnlyList<AppWindow> FindWindows(AppWindowTarget target) => Native.FindWindows(target);
    internal static bool IsCurrent(AppWindow window) => Native.IsCurrent(window);

    internal static Task<ActivationResult> ActivateAsync(AppWindowTarget target, Func<bool>? launch = null,
        CancellationToken cancellationToken = default) => ActivateCoreAsync(target, Native, launch, ActivationBudget, cancellationToken);

    // Only for freshly read handles (for example, controlled probes). UI menus and saved
    // snapshots must pass the descriptor captured when the window was first enumerated.
    internal static Task<ActivationResult> ActivateWindowsAsync(IEnumerable<IntPtr> handles, string name,
        CancellationToken cancellationToken = default)
    {
        // Snapshot ownership before awaiting so a recycled HWND cannot target another process.
        var windows = handles.Select(NativeAppWindowBackend.CaptureWindow).Where(window => window is not null)
            .Select(window => window!).ToArray();
        return ActivateWindowsAsync(windows, name, cancellationToken);
    }

    internal static async Task<ActivationResult> ActivateWindowsAsync(IReadOnlyList<AppWindow> windows, string name,
        CancellationToken cancellationToken = default)
    {
        var timer = Stopwatch.StartNew();
        var result = windows.Count == 0
            ? new ActivationResult(ActivationOutcome.WindowGone, IntPtr.Zero, timer.ElapsedMilliseconds)
            : await ActivateCandidatesAsync(windows, Native, timer, ActivationBudget, cancellationToken);
        ActivationDiagnostics.Record(name, result);
        return result;
    }

    internal static async Task<ActivationResult> ActivateCoreAsync(AppWindowTarget target, IAppWindowBackend backend,
        Func<bool>? launch, TimeSpan budget, CancellationToken cancellationToken = default)
    {
        var timer = Stopwatch.StartNew();
        ActivationResult result;
        try
        {
            var windows = await Task.Run(() => backend.FindWindows(target), cancellationToken)
                .WaitAsync(budget, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            if (windows.Count == 0)
            {
                if (launch is null) result = new(ActivationOutcome.NoWindow, IntPtr.Zero, timer.ElapsedMilliseconds);
                else
                {
                    // A shell launch can return no Process after successfully handing off to an
                    // existing app. The adapter reports acceptance, not a new process handle.
                    var accepted = await Task.Run(launch, cancellationToken);
                    result = new(accepted ? ActivationOutcome.LaunchRequested : ActivationOutcome.LaunchFailed,
                        IntPtr.Zero, timer.ElapsedMilliseconds);
                }
            }
            else result = await ActivateCandidatesAsync(windows, backend, timer, budget, cancellationToken);
        }
        catch (OperationCanceledException) { result = new(ActivationOutcome.Cancelled, IntPtr.Zero, timer.ElapsedMilliseconds); }
        catch (Exception exception) when (exception is TimeoutException or System.ComponentModel.Win32Exception or InvalidOperationException)
        { result = new(ActivationOutcome.DiscoveryFailed, IntPtr.Zero, timer.ElapsedMilliseconds); }
        ActivationDiagnostics.Record(target.Name, result);
        return result;
    }

    internal static async Task<ActivationResult> ActivateCandidatesAsync(IReadOnlyList<AppWindow> windows,
        IAppWindowBackend backend, Stopwatch timer, TimeSpan budget, CancellationToken cancellationToken)
    {
        var lastOutcome = ActivationOutcome.WindowGone;
        var lastWindow = IntPtr.Zero;
        try
        {
            // EnumWindows supplies front-to-back order. Only proceed to the next candidate
            // when the preferred window disappeared; a denied activation must not open another app.
            foreach (var candidate in windows)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!backend.IsCurrent(candidate)) continue;
                lastWindow = candidate.Handle;
                if (backend.IsMinimized(candidate.Handle)) backend.Restore(candidate.Handle);
                while (backend.IsCurrent(candidate) && backend.IsMinimized(candidate.Handle) && timer.Elapsed < budget)
                {
                    var remaining = budget - timer.Elapsed;
                    if (remaining <= TimeSpan.Zero) break;
                    await Task.Delay(remaining < TimeSpan.FromMilliseconds(25) ? remaining : TimeSpan.FromMilliseconds(25), cancellationToken);
                }
                if (!backend.IsCurrent(candidate)) continue;
                if (backend.IsMinimized(candidate.Handle))
                    return new(ActivationOutcome.RestoreFailed, candidate.Handle, timer.ElapsedMilliseconds);
                var popup = backend.ActivePopup(candidate);
                var requested = false;
                if (backend.IsEnabled(popup))
                {
                    backend.RequestForeground(popup);
                    requested = true;
                }
                lastOutcome = ActivationOutcome.ForegroundDenied;
                while (timer.Elapsed < budget)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (!backend.IsCurrent(candidate)) { lastOutcome = ActivationOutcome.WindowGone; break; }
                    var currentPopup = backend.ActivePopup(candidate);
                    var minimized = backend.IsMinimized(candidate.Handle);
                    // A newly opening modal can disable its owner before USER32 updates
                    // the last-active popup. Never claim that disabled owner as success.
                    // If no enabled target existed initially, allow its one foreground
                    // request after the modal finishes becoming visible.
                    if (!requested && backend.IsEnabled(currentPopup))
                    {
                        backend.RequestForeground(currentPopup);
                        requested = true;
                    }
                    if (!minimized && backend.IsEnabled(currentPopup) && backend.Foreground == currentPopup)
                        return new(ActivationOutcome.Activated, currentPopup, timer.ElapsedMilliseconds);
                    lastOutcome = minimized ? ActivationOutcome.RestoreFailed : ActivationOutcome.ForegroundDenied;
                    var remaining = budget - timer.Elapsed;
                    if (remaining <= TimeSpan.Zero) break;
                    await Task.Delay(remaining < TimeSpan.FromMilliseconds(25) ? remaining : TimeSpan.FromMilliseconds(25), cancellationToken);
                }
                if (lastOutcome != ActivationOutcome.WindowGone || timer.Elapsed >= budget) break;
            }
        }
        catch (OperationCanceledException) { lastOutcome = ActivationOutcome.Cancelled; }
        return new(lastOutcome, lastWindow, timer.ElapsedMilliseconds);
    }
}

internal sealed class NativeAppWindowBackend : IAppWindowBackend
{
    private const long ToolWindow = 0x80, AppWindowStyle = 0x40000, NoActivate = 0x08000000;
    private static readonly int CurrentSession = GetSession();
    private static int GetSession() { using var process = Process.GetCurrentProcess(); return process.SessionId; }

    public IReadOnlyList<AppWindow> FindWindows(AppWindowTarget target)
    {
        var windows = new List<AppWindow>();
        var identities = new Dictionary<uint, AppProcessIdentity?>();
        AppProcessIdentity? Identity(uint id)
        {
            if (!identities.TryGetValue(id, out var identity)) identities[id] = identity = ReadIdentity(id);
            return identity;
        }
        EnumWindows((window, _) =>
        {
            if (!IsApplicationWindow(window)) return true;
            GetWindowThreadProcessId(window, out var processId);
            var identity = Identity(processId);
            if (identity is null || identity.SessionId != CurrentSession) return true;
            var matches = target.Matches(identity);
            // Legacy UWP hosts own the top-level HWND; the child carries the application's
            // package identity. Do not group unrelated hosted applications together.
            if (!matches && identity.Name.Equals("ApplicationFrameHost", StringComparison.OrdinalIgnoreCase))
                EnumChildWindows(window, (child, _) =>
                {
                    GetWindowThreadProcessId(child, out var childId);
                    var childIdentity = Identity(childId);
                    matches = childIdentity is not null && childIdentity.SessionId == CurrentSession && target.Matches(childIdentity);
                    return !matches;
                }, IntPtr.Zero);
            if (!matches) return true;
            if (target.ExplorerFoldersOnly && WindowClass(window) is not ("CabinetWClass" or "ExploreWClass")) return true;
            var title = new StringBuilder(512);
            GetWindowText(window, title, title.Capacity);
            windows.Add(new(window, processId, title.ToString(), IsIconic(window)));
            return true;
        }, IntPtr.Zero);
        return windows;
    }

    internal static bool IsApplicationWindow(IntPtr window)
    {
        if (!IsWindow(window) || !IsWindowVisible(window) || IsCloaked(window)) return false;
        var style = GetWindowLongPtr(window, -20).ToInt64();
        if ((style & (ToolWindow | NoActivate)) != 0) return false;
        if (GetWindow(window, 4) != IntPtr.Zero && (style & AppWindowStyle) == 0) return false;
        return GetWindowTextLength(window) > 0 && WindowClass(window) is not ("Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd");
    }

    internal static AppWindow? CaptureWindow(IntPtr handle)
    {
        if (!IsApplicationWindow(handle)) return null;
        GetWindowThreadProcessId(handle, out var id);
        return ProcessIdToSessionId(id, out var session) && session == CurrentSession
            ? new(handle, id, "", IsIconic(handle)) : null;
    }

    public bool IsCurrent(AppWindow window)
    {
        if (!IsApplicationWindow(window.Handle)) return false;
        GetWindowThreadProcessId(window.Handle, out var id);
        return id == window.ProcessId;
    }

    public IntPtr ActivePopup(AppWindow window)
    {
        var selected = window.Handle;
        for (var depth = 0; depth < 16; depth++)
        {
            // GetLastActivePopup can still reference an earlier hidden tool window while
            // a modal dialog is being shown. USER32's enabled-owned-popup query resolves
            // the dialog that currently blocks the disabled owner instead.
            if (!IsWindowEnabled(selected))
            {
                var enabledPopup = GetWindow(selected, 6); // GW_ENABLEDPOPUP
                if (IsOwnedVisiblePopup(enabledPopup, selected, window.Handle) && IsWindowEnabled(enabledPopup))
                {
                    selected = enabledPopup;
                    continue;
                }
            }
            var popup = GetLastActivePopup(selected);
            if (!IsOwnedVisiblePopup(popup, selected, window.Handle)) break;
            // Only follow owned dialogs of the validated root, including dialogs created
            // by another process. Use the explicit owner chain: GA_ROOTOWNER can return
            // an owned overlapped WinForms dialog itself instead of its owner.
            selected = popup;
        }
        return selected;
    }

    private static bool IsOwnedVisiblePopup(IntPtr popup, IntPtr selected, IntPtr root) =>
        popup != IntPtr.Zero && popup != selected && IsWindow(popup) && IsWindowVisible(popup) &&
        !IsCloaked(popup) && HasOwner(popup, root);

    private static bool HasOwner(IntPtr popup, IntPtr root)
    {
        for (var depth = 0; depth < 32; depth++)
        {
            var owner = GetWindow(popup, 4); // GW_OWNER
            if (owner == root) return true;
            if (owner == IntPtr.Zero || owner == popup) return false;
            popup = owner;
        }
        return false;
    }

    public bool IsEnabled(IntPtr window) => IsWindowEnabled(window);
    public bool IsMinimized(IntPtr window) => IsIconic(window);
    public void Restore(IntPtr window) => ShowWindowAsync(window, 9);
    public void RequestForeground(IntPtr window)
    {
        // Avoid entering synchronous activation paths for an unresponsive UI thread.
        // This is a one-shot liveness check, not input attachment or a z-order loop.
        if (SendMessageTimeout(window, 0, IntPtr.Zero, IntPtr.Zero, 0x3, 50, out _) != IntPtr.Zero)
            SetForegroundWindow(window);
    }
    public IntPtr Foreground => GetForegroundWindow();

    private static bool IsCloaked(IntPtr handle) =>
        DwmGetWindowAttribute(handle, 14, out var cloaked, sizeof(int)) == 0 && cloaked != 0;
    private static string WindowClass(IntPtr handle)
    {
        var value = new StringBuilder(256);
        GetClassName(handle, value, value.Capacity);
        return value.ToString();
    }
    private static AppProcessIdentity? ReadIdentity(uint id)
    {
        try
        {
            using var process = Process.GetProcessById((int)id);
            using var handle = OpenProcess(0x1000, false, id);
            if (handle.IsInvalid) return null;
            var path = new StringBuilder(32768);
            uint size = (uint)path.Capacity;
            var executable = QueryFullProcessImageName(handle, 0, path, ref size) ? path.ToString() : null;
            uint length = 0;
            string? appId = null;
            if (GetApplicationUserModelId(handle, ref length, null) == 122 && length is > 0 and <= 1024)
            {
                var value = new StringBuilder((int)length);
                if (GetApplicationUserModelId(handle, ref length, value) == 0) appId = value.ToString();
            }
            return new((int)id, process.SessionId, process.ProcessName, executable, appId);
        }
        catch (Exception exception) when (exception is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
        { return null; }
    }

    private delegate bool EnumWindowProc(IntPtr window, IntPtr parameter);
    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumWindowProc callback, IntPtr parameter);
    [DllImport("user32.dll")] private static extern bool EnumChildWindows(IntPtr parent, EnumWindowProc callback, IntPtr parameter);
    [DllImport("user32.dll")] private static extern bool IsWindow(IntPtr window);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr window);
    [DllImport("user32.dll")] private static extern bool IsWindowEnabled(IntPtr window);
    [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr window);
    [DllImport("user32.dll")] private static extern bool ShowWindowAsync(IntPtr window, int command);
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr window);
    [DllImport("user32.dll")] private static extern IntPtr SendMessageTimeout(IntPtr window, uint message, IntPtr wParam,
        IntPtr lParam, uint flags, uint timeout, out IntPtr result);
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern IntPtr GetLastActivePopup(IntPtr window);
    [DllImport("user32.dll")] private static extern IntPtr GetWindow(IntPtr window, uint command);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] private static extern IntPtr GetWindowLongPtr(IntPtr window, int index);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr window, out uint id);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr window, StringBuilder value, int count);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowText(IntPtr window, StringBuilder value, int count);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowTextLength(IntPtr window);
    [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(IntPtr window, int attribute, out int value, int size);
    [DllImport("kernel32.dll")] private static extern SafeProcessHandle OpenProcess(uint access, bool inherit, uint id);
    [DllImport("kernel32.dll")] private static extern bool ProcessIdToSessionId(uint id, out int session);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern bool QueryFullProcessImageName(SafeProcessHandle handle, uint flags, StringBuilder path, ref uint size);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern int GetApplicationUserModelId(SafeProcessHandle handle, ref uint length, StringBuilder? value);
}

internal static class ActivationDiagnostics
{
    private static int _pruned;

    internal static void Record(string name, ActivationResult result)
    {
        if (RollingLog.IsSuppressed) return;
        _ = Task.Run(() =>
        {
            var directory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MacMakeover", "logs");
            if (Interlocked.Exchange(ref _pruned, 1) == 0)
                RollingLog.PrunePidLogs(directory, "activation-", ".jsonl", Environment.ProcessId);
            var path = Path.Combine(directory, $"activation-{Environment.ProcessId}.jsonl");
            var line = JsonSerializer.Serialize(new
            {
                at = DateTimeOffset.UtcNow,
                app = name,
                outcome = result.Outcome.ToString(),
                window = result.Window.ToInt64(),
                elapsedMs = result.ElapsedMilliseconds
            });
            RollingLog.AppendLine(path, line, RollingLog.DefaultMaxBytes,
                exception => Debug.WriteLine(exception.Message));
        });
    }
}
