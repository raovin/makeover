using MacMakeover.Shell;

namespace MacMakeover.Dock;

internal static class DockModeCommands
{
    internal static bool TryRun(string[] args)
    {
        if (args.Contains("--mode-test", StringComparer.OrdinalIgnoreCase))
        {
            Environment.ExitCode = DockModeTests.RunAsync().GetAwaiter().GetResult();
            return true;
        }
        var modeIndex = Array.FindIndex(args, arg => arg.Equals("--mode", StringComparison.OrdinalIgnoreCase));
        var statusRequested = args.Contains("--status", StringComparer.OrdinalIgnoreCase);
        if (modeIndex < 0 && !statusRequested) return false;
        DockModeStatus status;
        if (modeIndex >= 0)
        {
            var mode = modeIndex + 1 < args.Length ? args[modeIndex + 1].ToLowerInvariant() : "";
            status = mode switch
            {
                "dock" => DockModeClient.SetModeAsync(DockMode.Dock).GetAwaiter().GetResult(),
                "native-taskbar" => DockModeClient.SetModeAsync(DockMode.NativeTaskbar).GetAwaiter().GetResult(),
                _ => new(DockMode.Dock, false, "Use --mode dock or --mode native-taskbar.")
            };
        }
        else status = DockModeClient.GetStatusAsync().GetAwaiter().GetResult();
        Console.WriteLine(DockModeProtocol.Serialize(status));
        // WinExe processes do not always inherit a console; --output also supports script callers.
        var outputIndex = Array.FindIndex(args, arg => arg.Equals("--output", StringComparison.OrdinalIgnoreCase));
        if (outputIndex >= 0 && outputIndex + 1 < args.Length)
            File.WriteAllText(args[outputIndex + 1], DockModeProtocol.Serialize(status));
        Environment.ExitCode = status.Error is null ? 0 : 1;
        return true;
    }
}
