using System.Diagnostics;

namespace MacMakeover.Dock;

internal static class NativeTaskbarIdentity
{
    internal static bool Matches(string windowClass, string processName, int processSession, int currentSession) =>
        windowClass is "Shell_TrayWnd" or "Shell_SecondaryTrayWnd" &&
        processName.Equals("explorer", StringComparison.OrdinalIgnoreCase) &&
        processSession == currentSession;

    internal static bool IsCurrentExplorerTaskbar(IntPtr window)
    {
        if (window == IntPtr.Zero || !NativeMethods.IsWindow(window)) return false;
        var windowClass = RunningAppSnapshot.WindowClass(window);
        if (windowClass is not ("Shell_TrayWnd" or "Shell_SecondaryTrayWnd")) return false;
        NativeMethods.GetWindowThreadProcessId(window, out var processId);
        if (processId == 0 || processId > int.MaxValue) return false;
        try
        {
            using var process = Process.GetProcessById((int)processId);
            using var current = Process.GetCurrentProcess();
            return Matches(windowClass, process.ProcessName, process.SessionId, current.SessionId);
        }
        catch (ArgumentException) { return false; }
        catch (InvalidOperationException) { return false; }
        catch (System.ComponentModel.Win32Exception) { return false; }
    }
}
