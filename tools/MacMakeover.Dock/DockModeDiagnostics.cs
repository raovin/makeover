using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Threading.Channels;
using MacMakeover.Shell;

namespace MacMakeover.Dock;

internal sealed record DockModeTrace(string Reason, string Phase, long ElapsedMilliseconds,
    DockMode RequestedMode, DockModeStatus Status, string? Detail = null);

internal static class DockModeDiagnostics
{
    private static readonly Channel<string> Entries = Channel.CreateBounded<string>(new BoundedChannelOptions(256)
    {
        SingleReader = true,
        FullMode = BoundedChannelFullMode.DropOldest
    });
    private static long _sequence;
    private static int _pruned;

    static DockModeDiagnostics() => _ = Task.Run(WriteAsync);

    internal static void Record(DockModeTrace entry)
    {
        if (RollingLog.IsSuppressed) return;
        var sequence = Interlocked.Increment(ref _sequence);
        var at = DateTimeOffset.UtcNow;
        Entries.Writer.TryWrite(JsonSerializer.Serialize(new { at, sequence, reason = entry.Reason,
            phase = entry.Phase, elapsedMs = entry.ElapsedMilliseconds,
            requestedMode = entry.RequestedMode.ToString(), mode = entry.Status.Mode.ToString(),
            transitioning = entry.Status.Transitioning, error = entry.Status.Error, detail = entry.Detail }));
    }

    private static async Task WriteAsync()
    {
        await foreach (var line in Entries.Reader.ReadAllAsync())
        {
            var directory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "MacMakeover", "logs");
            if (Interlocked.Exchange(ref _pruned, 1) == 0)
                RollingLog.PrunePidLogs(directory, "dock-mode-", ".jsonl", Environment.ProcessId);
            var path = Path.Combine(directory, $"dock-mode-{Environment.ProcessId}.jsonl");
            RollingLog.AppendLine(path, line, RollingLog.DefaultMaxBytes,
                exception => Debug.WriteLine(exception));
        }
    }

    internal static string DescribeReservation(Screen screen, int expected, string recoveryStatus)
    {
        var monitor = NativeMethods.MonitorFromPoint(new NativeMethods.NativePoint
        {
            X = screen.Bounds.Left + screen.Bounds.Width / 2,
            Y = screen.Bounds.Top + screen.Bounds.Height / 2
        }, 2);
        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        var fresh = monitor != IntPtr.Zero && GetMonitorInfo(monitor, ref info)
            ? $"{info.Bounds.Left},{info.Bounds.Top},{info.Bounds.Right},{info.Bounds.Bottom}; " +
              $"work={info.WorkArea.Left},{info.WorkArea.Top},{info.WorkArea.Right},{info.WorkArea.Bottom}"
            : "unavailable";
        return $"{screen.DeviceName}: expected={expected}; cached={screen.Bounds.Bottom - screen.WorkingArea.Bottom}; " +
            $"native={fresh}; recovery={recoveryStatus}";
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo
    {
        internal int Size;
        internal NativeMethods.Rect Bounds;
        internal NativeMethods.Rect WorkArea;
        internal uint Flags;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);
}
