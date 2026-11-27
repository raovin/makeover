namespace MacMakeover.Dock;

internal static class DockAiApps
{
    private static readonly HashSet<string> AppIds = new(StringComparer.OrdinalIgnoreCase)
    {
        "Claude_pzs8sxrjxfjjc!Claude",
        "OpenAI.Codex_2p2nqsd0c76g0!App",
        "OpenAI.CodexBeta_2p2nqsd0c76g0!App",
        "electron.app.Grok Bot",
        "Google.Antigravity",
        "electron.app.Antigravity"
    };

    private static readonly HashSet<string> ProcessNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "Claude", "ChatGPT", "ChatGPT Beta", "ChatGPT (Beta)", "Codex", "CodexBeta",
        "Grok", "Grok Bot", "GrokBot", "Gemini", "Antigravity"
    };

    private static bool Matches(PinnedApp pin) =>
        pin.ProcessNames.Any(ProcessNames.Contains) || Matches(null, pin.ExecutablePath, pin.AppId);

    internal static bool Matches(string? processName, string? executablePath, string? appId) =>
        (appId is not null && AppIds.Contains(appId)) ||
        (processName is not null && ProcessNames.Contains(processName)) ||
        (Path.GetFileNameWithoutExtension(executablePath) is { } executable && ProcessNames.Contains(executable));

    internal static IReadOnlyList<PinnedApp> VisiblePins(IReadOnlyList<PinnedApp> pins, bool aiHidden) =>
        aiHidden ? pins.Where(pin => !Matches(pin)).ToArray() : pins;

    internal static IReadOnlyList<RunningAppSnapshot> VisibleRunningApps(IReadOnlyList<RunningAppSnapshot> apps, bool aiHidden) =>
        aiHidden
            ? apps.Where(app => !Matches(app.ProcessName, app.ExecutablePath, app.AppUserModelId)).ToArray()
            : apps;

    internal static IEnumerable<string> MergePinOrder(IReadOnlyList<PinnedApp> pins, IReadOnlyList<string> visibleOrder)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var nextVisible = 0;
        foreach (var pin in pins)
        {
            var candidate = Matches(pin)
                ? pin.Name
                : (nextVisible < visibleOrder.Count ? visibleOrder[nextVisible++] : pin.Name);
            if (seen.Add(candidate)) yield return candidate;
        }
        while (nextVisible < visibleOrder.Count)
        {
            var extra = visibleOrder[nextVisible++];
            if (seen.Add(extra)) yield return extra;
        }
    }
}
