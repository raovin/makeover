using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace MacMakeover.Dock;

internal sealed record AppQuitTarget(
    string Name,
    string[] ProcessNames,
    string? ExecutablePath,
    string? AppUserModelId = null)
{
    private static readonly HashSet<string> SharedProcesses = new(StringComparer.OrdinalIgnoreCase)
    {
        "explorer", "ApplicationFrameHost", "RuntimeBroker", "dllhost", "svchost",
        "System", "Registry", "smss", "csrss", "wininit", "winlogon", "services",
        "lsass", "dwm", "fontdrvhost", "sihost", "ShellExperienceHost",
        "StartMenuExperienceHost", "SearchHost", "TextInputHost", "LockApp", "LogonUI",
        "MacMakeover.Dock", "MacMakeover.MenuBar", "MacMakeover.MenuHost", "MacMakeover.Supervisor"
    };

    internal bool IsAllowed => ProcessNames.Length > 0 &&
        ProcessNames.All(IsPrivateProcess) &&
        (!string.IsNullOrWhiteSpace(ExecutablePath) || !string.IsNullOrWhiteSpace(AppUserModelId));

    internal static bool IsPrivateProcess(string processName) => !SharedProcesses.Contains(processName);

    internal bool Matches(ProcessIdentity identity)
    {
        if (!IsAllowed || !ProcessNames.Contains(identity.ProcessName, StringComparer.OrdinalIgnoreCase)) return false;
        if (!string.IsNullOrWhiteSpace(AppUserModelId) && !string.IsNullOrWhiteSpace(identity.AppUserModelId))
        {
            return AppUserModelId.Equals(identity.AppUserModelId, StringComparison.OrdinalIgnoreCase);
        }

        // Window discovery can fall back to a process name. Termination must have an exact identity.
        var expected = ProcessIdentityReader.NormalizeExecutablePath(ExecutablePath);
        var actual = ProcessIdentityReader.NormalizeExecutablePath(identity.ExecutablePath);
        return expected is not null && actual is not null &&
            expected.Equals(actual, StringComparison.OrdinalIgnoreCase);
    }
}

internal enum AppQuitResult { Cancelled, Exited, Failed }

internal static class AppQuitter
{
    internal static bool IsRunning(AppQuitTarget target)
    {
        using var request = QuitRequest.Capture(target);
        return request.HasProcesses;
    }

    internal static async Task<AppQuitResult> QuitAsync(AppQuitTarget target, Func<string, bool> confirm)
    {
        using var request = QuitRequest.Capture(target);
        if (!request.HasProcesses) return AppQuitResult.Exited;
        if (!confirm(target.Name)) return AppQuitResult.Cancelled;
        return await Task.Run(request.Quit).ConfigureAwait(false);
    }

    private sealed class QuitRequest(List<Process> processes) : IDisposable
    {
        internal bool HasProcesses => processes.Count > 0;

        internal static QuitRequest Capture(AppQuitTarget target)
        {
            var processes = new List<Process>();
            if (!target.IsAllowed) return new QuitRequest(processes);
            using var currentProcess = Process.GetCurrentProcess();
            foreach (var name in target.ProcessNames.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                foreach (var process in Process.GetProcessesByName(name))
                {
                    var retain = false;
                    try
                    {
                        if (process.Id == Environment.ProcessId || process.SessionId != currentProcess.SessionId) continue;
                        var identity = ProcessIdentityReader.TryRead(process);
                        if (identity is null || !target.Matches(identity)) continue;
                        // Keep the process handle open across confirmation so a reused PID cannot become a target.
                        _ = process.SafeHandle;
                        if (process.HasExited) continue;
                        processes.Add(process);
                        retain = true;
                    }
                    catch (Win32Exception) { }
                    catch (InvalidOperationException) { }
                    finally { if (!retain) process.Dispose(); }
                }
            }
            return new QuitRequest(processes);
        }

        internal AppQuitResult Quit()
        {
            try { CaptureHelpers(); }
            catch (Win32Exception) { return AppQuitResult.Failed; }
            foreach (var process in processes.AsEnumerable().Reverse())
            {
                try
                {
                    if (process.HasExited) continue;
                    process.Kill();
                }
                catch (Win32Exception) { }
                catch (InvalidOperationException) { }
            }

            var timer = Stopwatch.StartNew();
            var exited = true;
            foreach (var process in processes)
            {
                try
                {
                    var remaining = Math.Max(0, 3000 - (int)timer.ElapsedMilliseconds);
                    if (!process.WaitForExit(remaining)) exited = false;
                }
                catch (Win32Exception) { exited = false; }
                catch (InvalidOperationException) { }
            }
            return exited ? AppQuitResult.Exited : AppQuitResult.Failed;
        }

        private void CaptureHelpers()
        {
            var capturedAt = DateTime.UtcNow;
            var parents = ReadProcessParents();
            var children = parents.ToLookup(pair => pair.Value, pair => pair.Key);
            var knownIds = processes.Select(process => process.Id).ToHashSet();
            using var currentProcess = Process.GetCurrentProcess();
            for (var index = 0; index < processes.Count; index++)
            {
                var parent = processes[index];
                try
                {
                    if (parent.HasExited) continue;
                    var parentStart = parent.StartTime.ToUniversalTime();
                    foreach (var childId in children[parent.Id])
                    {
                        if (childId == Environment.ProcessId || knownIds.Contains(childId)) continue;
                        Process? child = null;
                        try
                        {
                            child = Process.GetProcessById(childId);
                            _ = child.SafeHandle;
                            if (child.HasExited || child.SessionId != currentProcess.SessionId ||
                                !AppQuitTarget.IsPrivateProcess(child.ProcessName)) continue;
                            var childStart = child.StartTime.ToUniversalTime();
                            if (childStart < parentStart || childStart > capturedAt) continue;
                            processes.Add(child);
                            knownIds.Add(childId);
                            child = null;
                        }
                        catch (ArgumentException) { }
                        catch (Win32Exception) { }
                        catch (InvalidOperationException) { }
                        finally { child?.Dispose(); }
                    }
                }
                catch (Win32Exception) { }
                catch (InvalidOperationException) { }
            }
        }

        public void Dispose()
        {
            foreach (var process in processes) process.Dispose();
        }
    }

    private static Dictionary<int, int> ReadProcessParents()
    {
        using var snapshot = CreateToolhelp32Snapshot(0x00000002, 0);
        if (snapshot.IsInvalid) throw new Win32Exception(Marshal.GetLastWin32Error());
        var entry = new ProcessEntry { Size = (uint)Marshal.SizeOf<ProcessEntry>() };
        if (!Process32First(snapshot, ref entry)) throw new Win32Exception(Marshal.GetLastWin32Error());
        var parents = new Dictionary<int, int>();
        do { parents[(int)entry.ProcessId] = (int)entry.ParentProcessId; }
        while (Process32Next(snapshot, ref entry));
        const int ErrorNoMoreFiles = 18;
        if (Marshal.GetLastWin32Error() != ErrorNoMoreFiles) throw new Win32Exception(Marshal.GetLastWin32Error());
        return parents;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ProcessEntry
    {
        public uint Size;
        public uint Usage;
        public uint ProcessId;
        public UIntPtr DefaultHeapId;
        public uint ModuleId;
        public uint Threads;
        public uint ParentProcessId;
        public int BasePriority;
        public uint Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string Executable;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern SafeFileHandle CreateToolhelp32Snapshot(uint flags, uint processId);
    [DllImport("kernel32.dll", EntryPoint = "Process32FirstW", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool Process32First(SafeFileHandle snapshot, ref ProcessEntry entry);
    [DllImport("kernel32.dll", EntryPoint = "Process32NextW", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool Process32Next(SafeFileHandle snapshot, ref ProcessEntry entry);
}
