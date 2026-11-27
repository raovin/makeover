using Microsoft.Win32;
using System.Collections.Concurrent;
using System.Text.Json;
using MacMakeover.Shell;

namespace MacMakeover.MenuBar;

internal static class Program
{
    private const string MutexName = "Local\\MacMakeover.MenuBar";

    [STAThread]
    private static void Main(string[] args)
    {
        var preview = args.Any(arg => arg.Equals("--preview", StringComparison.OrdinalIgnoreCase));
        var previewAll = args.Any(arg => arg.Equals("--preview-all", StringComparison.OrdinalIgnoreCase));
        var previewPower = args.FirstOrDefault(arg => arg.StartsWith("--preview-power=", StringComparison.OrdinalIgnoreCase))?
            .Split('=', 2)[1];
        if (args.Length == 1 && args[0].Equals("--record-agy-usage", StringComparison.OrdinalIgnoreCase))
        {
            using var input = Console.OpenStandardInput();
            GeminiUsageReader.RecordStatusLine(input);
            return;
        }
        if (args.Length >= 2 && args[0].Equals("--snapshot-usage", StringComparison.OrdinalIgnoreCase))
        {
            RollingLog.SuppressForProcess();
            var readers = new IProviderUsageReader[]
            {
                new CodexUsageReader(), new ClaudeUsageReader(), new GrokUsageReader(), new GeminiUsageReader()
            };
            var results = new List<ProviderUsageReadResult>();
            foreach (var reader in readers)
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(reader.ReadTimeoutSeconds));
                results.Add(reader.ReadAsync(timeout.Token).GetAwaiter().GetResult());
            }
            File.WriteAllText(args[1], JsonSerializer.Serialize(
                AiProviderUsagePolicy.ApplyResults(AiProviderUsageSnapshot.Empty,
                    results[0], results[1], results[2], results[3], DateTimeOffset.UtcNow),
                new JsonSerializerOptions { WriteIndented = true }));
            return;
        }
        if (args.Length >= 2 && args[0].Equals("--snapshot-tray", StringComparison.OrdinalIgnoreCase))
        {
            RollingLog.SuppressForProcess();
            File.WriteAllText(args[1], JsonSerializer.Serialize(
                TrayAppProvider.Capture(),
                new JsonSerializerOptions { WriteIndented = true }));
            return;
        }
        if (args.Length >= 2 && args[0].Equals("--render-qa", StringComparison.OrdinalIgnoreCase))
        {
            RollingLog.SuppressForProcess();
            Environment.ExitCode = RenderOffscreenQa(args[1]);
            return;
        }
        if (args.Any(arg => arg.Equals("--self-test", StringComparison.OrdinalIgnoreCase)))
        {
            RollingLog.SuppressForProcess();
            Environment.ExitCode = PowerStateSelfTest() ? 0 : 2;
            return;
        }
        var mutexName = preview ? MutexName + ".Preview" : MutexName;
        using var mutex = new Mutex(initiallyOwned: true, mutexName, out var createdNew);
        if (!createdNew) return;

        ApplicationConfiguration.Initialize();
        Application.ThreadException += (_, e) => AppLog.Write("Thread exception: " + e.Exception);
        AppDomain.CurrentDomain.UnhandledException += (_, e) => AppLog.Write("Unhandled exception: " + e.ExceptionObject);
        using var context = new MenuBarContext(preview, previewAll, preview ? previewPower : null);
        Application.Run(context);
    }

    private static bool PowerStateSelfTest()
    {
        var battery = SystemSnapshot.Empty with
        {
            BatteryPercent = 42,
            OnAcPower = false,
            Charging = false,
            PowerMode = PowerModeKind.Saver
        };
        var charging = battery with { OnAcPower = true, Charging = true, PowerMode = PowerModeKind.Performance };
        var pluggedIn = battery with { BatteryPercent = 94, OnAcPower = true, Charging = false, PowerMode = PowerModeKind.Balanced };
        return SystemStateProvider.ClassifyPowerMode(new Guid("961cc777-2547-4f9d-8174-7d86181b8a7a")) == PowerModeKind.Saver &&
               MenuRouter.SessionPipeNameSelfTest() &&
               MenuCommandDispatcher.SelfTest() &&
               RollingLog.SelfTest() &&
               VolumeStepQueue.SelfTest() &&
               MenuBarForm.WheelDeltaToVolumeDelta(120) > 0F &&
               MenuBarForm.WheelDeltaToVolumeDelta(-120) < 0F &&
               MenuBarForm.WheelDeltaToVolumeDelta(0) == 0F &&
               SystemStateProvider.ResolvePowerMode(Guid.Empty, true, new Guid("961cc777-2547-4f9d-8174-7d86181b8a7a"), true) == PowerModeKind.Saver &&
               SystemStateProvider.ResolvePowerMode(new Guid("ded574b5-45a0-4f42-8737-46345c09c238"), true, Guid.Empty, true) == PowerModeKind.Performance &&
               SystemStateProvider.ClassifyPowerMode(Guid.Empty) == PowerModeKind.Balanced &&
               SystemStateProvider.ClassifyPowerMode(new Guid("381b4222-f694-41f0-9685-ff5bb260df2e")) == PowerModeKind.Balanced &&
               SystemStateProvider.ClassifyPowerMode(new Guid("ded574b5-45a0-4f42-8737-46345c09c238")) == PowerModeKind.Performance &&
               MenuBarForm.PowerSourceLabel(battery) == "42%" &&
               MenuBarForm.PowerModeLabel(battery.PowerMode) == "Power saver" &&
               MenuBarForm.PowerSourceLabel(charging) == "42%" &&
               MenuBarForm.ShowsExternalPowerIndicator(charging) &&
               MenuBarForm.PowerModeLabel(charging.PowerMode) == "High performance" &&
               MenuBarForm.PowerSourceLabel(pluggedIn) == "94%" &&
               MenuBarForm.ShowsExternalPowerIndicator(pluggedIn) &&
               !MenuBarForm.ShowsExternalPowerIndicator(battery) &&
               MenuBarForm.PowerModeLabel(pluggedIn.PowerMode) == "Balanced" &&
               SystemStateProvider.FriendlyAppName("notepad", "handover.txt - Notepad", "Notepad") == "Notepad" &&
               SystemStateProvider.FriendlyAppName("mspaint", "Untitled - Paint", "mspaint.exe") == "Paint" &&
               SystemStateProvider.FriendlyAppName("acmeeditor", "Quarterly Plan.txt - Acme Editor", "Acme Editor") == "Acme Editor" &&
               SystemStateProvider.FriendlyAppName("acmeeditor", "Quarterly Plan.txt - Acme Editor") == "acmeeditor" &&
               SystemStateProvider.FriendlyAppName("ApplicationFrameHost", "Settings", "Application Frame Host") == "Settings" &&
               TrayAppProvider.ExpandExecutablePath("{F38BF404-1D43-42F2-9305-67DE0B28FC23}\\explorer.exe") == Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe") &&
               TrayAppProviderSelfTest() &&
               TrayNativeDispatchSelfTest() &&
               TrayPrimaryActionSelfTest() &&
               DockModeControlSelfTest() &&
               TrayIconCacheSelfTest() &&
               TrayLayoutSelfTest() &&
               ManagedDisposeSelfTest() &&
               DisplayRebuildSelfTest() &&
                TelemetryLayoutSelfTest() &&
                OpenAiBlossomSelfTest() &&
                ProviderLogoSelfTest() &&
                AppBarRegistrationSelfTest() &&
               ProviderUsageSelfTest() &&
               RenderedNotificationTokenSelfTest() &&
               MenuBarForm.IsShowDesktopCorner(new Point(0, 0), new Size(1280, 20), 8) &&
               MenuBarForm.IsShowDesktopCorner(new Point(1279, 0), new Size(1280, 20), 8) &&
               !MenuBarForm.IsShowDesktopCorner(new Point(8, 0), new Size(1280, 20), 8) &&
               !MenuBarForm.IsShowDesktopCorner(new Point(1271, 8), new Size(1280, 20), 8);
    }

    private static int RenderOffscreenQa(string outputDirectory)
    {
        try
        {
            ApplicationConfiguration.Initialize();
            Directory.CreateDirectory(outputDirectory);
            var executablePath = Environment.ProcessPath ?? string.Empty;
            var elevenApps = BuildQaTrayApps(executablePath, 11);
            var manyApps = BuildQaTrayApps(executablePath, 32);
            var scenarios = new[]
            {
                new QaRenderScenario("normal-1280-11", 1280, 1F, elevenApps),
                new QaRenderScenario("narrow-800-11", 800, 1F, elevenApps),
                new QaRenderScenario("highdpi-150-1280-11", 1280, 1.5F, elevenApps),
                new QaRenderScenario("highdpi-150-800-11", 800, 1.5F, elevenApps),
                new QaRenderScenario("highdpi-1280-11", 1280, 2F, elevenApps),
                new QaRenderScenario("highdpi-200-800-11", 800, 2F, elevenApps),
                new QaRenderScenario("highdpi-1280-32", 1280, 2F, manyApps),
                new QaRenderScenario("native-tray-1280-11", 1280, 1F, elevenApps, DockMode.NativeTaskbar),
                new QaRenderScenario("native-tray-highdpi-800-11", 800, 2F, elevenApps, DockMode.NativeTaskbar)
            };
            var manifest = new List<object>(scenarios.Length);
            foreach (var scenario in scenarios)
            {
                var snapshot = BuildQaSnapshot(scenario.TrayApps);
                using var bitmap = MenuBarForm.RenderOffscreen(
                    snapshot,
                    scenario.Width,
                    scenario.VisualScale,
                    scenario.Mode);
                var outputPath = Path.Combine(outputDirectory, scenario.Name + ".png");
                bitmap.Save(outputPath, System.Drawing.Imaging.ImageFormat.Png);
                manifest.Add(new
                {
                    scenario.Name,
                    scenario.Width,
                    scenario.VisualScale,
                    Mode = scenario.Mode.ToString(),
                    TrayCount = scenario.TrayApps.Count,
                    Output = outputPath
                });
            }

            File.WriteAllText(
                Path.Combine(outputDirectory, "manifest.json"),
                JsonSerializer.Serialize(manifest, new JsonSerializerOptions { WriteIndented = true }));
            return 0;
        }
        catch (Exception ex)
        {
            AppLog.Write("Offscreen render QA failed: " + ex);
            return 1;
        }
    }

    private static SystemSnapshot BuildQaSnapshot(IReadOnlyList<TrayAppSnapshot> trayApps) =>
        SystemSnapshot.Empty with
        {
            CpuPercent = 42,
            UsedMemoryGb = 11.0,
            TotalMemoryGb = 32.0,
            DownloadBytesPerSecond = 1024L * 1024L,
            UploadBytesPerSecond = 16L * 1024L,
            BatteryPercent = 77,
            OnAcPower = true,
            Charging = true,
            PowerMode = PowerModeKind.Performance,
            Connection = ConnectionKind.Wifi,
            ConnectionName = "Wi-Fi",
            ActiveApp = "Visual Studio Code",
            TrayApps = trayApps
        };

    private static IReadOnlyList<TrayAppSnapshot> BuildQaTrayApps(string executablePath, int count)
    {
        var apps = new List<TrayAppSnapshot>(count);
        for (var index = 0; index < count; index++)
        {
            var name = index switch
            {
                0 => "Awake & Available",
                1 => "Cloud Drive",
                2 => "Bluetooth Helper",
                3 => "Update Service",
                4 => "Security Agent",
                5 => "Audio Console",
                6 => "Sync Client",
                7 => "Power Utility",
                8 => "Display Manager",
                9 => "Chat Client",
                10 => "Tailscale",
                _ => $"Tray App {index + 1:00}"
            };
            var path = index == 10
                ? @"C:\Program Files\Tailscale\tailscale-ipn.exe"
                : executablePath;
            apps.Add(new TrayAppSnapshot(
                $"qa-{index:00}",
                name,
                path,
                index == 0));
        }

        return apps;
    }

    private sealed record QaRenderScenario(
        string Name,
        int Width,
        float VisualScale,
        IReadOnlyList<TrayAppSnapshot> TrayApps,
        DockMode Mode = DockMode.Dock);

    private static bool TrayAppProviderSelfTest()
    {
        var liveGuid = new Guid("11111111-1111-1111-1111-111111111111");
        var staleGuid = new Guid("22222222-2222-2222-2222-222222222222");
        var secondLiveGuid = new Guid("33333333-3333-3333-3333-333333333333");
        const string multiPath = @"C:\Apps\multi.exe";
        const string legacyPath = @"C:\Apps\legacy.exe";
        var registrations = new[]
        {
            new TrayAppSnapshot("live", "Live", multiPath, false, "one", liveGuid),
            new TrayAppSnapshot("live-duplicate", "Live", multiPath, true, "two", liveGuid),
            new TrayAppSnapshot("live-two", "Live two", multiPath, false, "four", secondLiveGuid),
            new TrayAppSnapshot("stale", "Stale", multiPath, true, "three", staleGuid),
            new TrayAppSnapshot("multi-legacy-a", "Legacy", multiPath, false, "snapshot-a"),
            new TrayAppSnapshot("multi-legacy-b", "Legacy", multiPath, true, "snapshot-b"),
            new TrayAppSnapshot("legacy-a", "Legacy", legacyPath, false, "snapshot-a"),
            new TrayAppSnapshot("legacy-b", "Legacy", legacyPath, true, "snapshot-b")
        };
        var processSnapshotCalls = 0;
        var noRunningCandidates = TrayAppProvider.FindRunningCandidatePaths(
            registrations,
            () =>
            {
                processSnapshotCalls++;
                return [];
            });
        var selected = TrayAppProvider.SelectLive(
            registrations,
            new HashSet<string>(new[] { multiPath, legacyPath }, StringComparer.OrdinalIgnoreCase),
            guid => guid == liveGuid || guid == secondLiveGuid);
        return selected.Count == 3 &&
               processSnapshotCalls == 1 &&
               noRunningCandidates.Count == 0 &&
               selected.Any(item => item.Key == "live-duplicate" && item.IconGuid == liveGuid) &&
               selected.Any(item => item.Key == "live-two" && item.IconGuid == secondLiveGuid) &&
               selected.Any(item => item.Key == "legacy-b" && item.IconGuid is null) &&
               selected.All(item => !item.Key.StartsWith("multi-legacy", StringComparison.Ordinal)) &&
               TrayAppProvider.ResolveDisplayName(
                   null,
                   @"C:\Program Files\Tailscale\tailscale-ipn.exe") == "Tailscale" &&
               TrayAppProvider.ResolveDisplayName("  Existing tooltip  ", multiPath) == "Existing tooltip" &&
               TrayAppProvider.ResolveDisplayName(null, @"C:\Apps\foo_bar.exe") == "Foo Bar" &&
               TrayAppProvider.ParseIconGuid(liveGuid.ToByteArray()) == liveGuid &&
               TrayAppProvider.ParseIconGuid(liveGuid.ToString("D")) == liveGuid &&
               TrayAppProvider.ParseIconGuid(null) is null &&
               TrayAppProvider.ParseIconGuid("not-a-guid") is null &&
               TrayAppProvider.ParseIconGuid(Guid.Empty) is null;
    }

    private static bool TrayNativeDispatchSelfTest() =>
        NativeMethods.IsKnownWalkTrayClient(@"C:\Program Files\Tailscale\tailscale-ipn.exe") &&
        !NativeMethods.IsKnownWalkTrayClient(@"C:\Program Files\Other\other.exe") &&
        NativeMethods.ShouldDispatchWalkContextMenu(@"C:\Program Files\Tailscale\tailscale-ipn.exe", 1) &&
        !NativeMethods.ShouldDispatchWalkContextMenu(@"C:\Program Files\Tailscale\tailscale-ipn.exe", 2) &&
        !NativeMethods.ShouldDispatchWalkContextMenu(@"C:\Program Files\Other\other.exe", 1) &&
        NativeMethods.PackWalkContextMenu(100, 200).ToInt64() == 0x00C80064 &&
        NativeMethods.PackWalkContextMenuMessage().ToInt64() == NativeMethods.WmContextMenu &&
        TrayAppLauncher.GetContextMenuDispatch(new TrayAppSnapshot(
            "awake", "Awake", @"C:\Apps\AwakeAndAvailable.exe", false)) ==
            TrayAppLauncher.ContextMenuDispatch.ExistingAwakeMenu &&
        TrayAppLauncher.GetContextMenuDispatch(new TrayAppSnapshot(
            "awake-guid", "Awake", @"C:\Apps\AwakeAndAvailable.exe", false, "", Guid.NewGuid())) ==
            TrayAppLauncher.ContextMenuDispatch.ExistingAwakeMenu &&
        TrayAppLauncher.GetContextMenuDispatch(new TrayAppSnapshot(
            "unknown-guid", "Other", @"C:\Apps\other.exe", false, "", Guid.NewGuid())) ==
            TrayAppLauncher.ContextMenuDispatch.Unavailable &&
        TrayAppLauncher.GetContextMenuDispatch(new TrayAppSnapshot(
            "tailscale-guid", "Tailscale", @"C:\Program Files\Tailscale\tailscale-ipn.exe", false, "", Guid.NewGuid())) ==
            TrayAppLauncher.ContextMenuDispatch.NativeIcon;

    private static bool TrayPrimaryActionSelfTest() =>
        TrayPrimaryActionSelfTestAsync().GetAwaiter().GetResult();

    private static async Task<bool> TrayPrimaryActionSelfTestAsync()
    {
        var tailscale = new TrayAppSnapshot("tailscale", "Tailscale",
            @"C:\Program Files\Tailscale\tailscale-ipn.exe", false, "", Guid.NewGuid());
        var awake = new TrayAppSnapshot("awake", "Awake", @"C:\Apps\AwakeAndAvailable.exe", false);
        var other = new TrayAppSnapshot("other", "Other", @"C:\Apps\other.exe", false, "", Guid.NewGuid());
        var anchor = new Point(-100, 42);
        var menuCalls = 0;
        var activationCalls = 0;
        var nativeTrayCalls = 0;
        bool Show(TrayAppSnapshot app, Point point)
        {
            menuCalls++;
            return point == anchor && (app == tailscale || app == awake);
        }
        Task<ActivationResult> Activate(TrayAppSnapshot app)
        {
            activationCalls++;
            return Task.FromResult(new ActivationResult(ActivationOutcome.Activated, new IntPtr(42), 12));
        }
        Task<bool> ExposeNativeTray() { nativeTrayCalls++; return Task.FromResult(true); }
        async Task<TrayAppLauncher.OpenResult> Open(TrayAppSnapshot app) =>
            await TrayAppLauncher.OpenAsync(app, anchor, ExposeNativeTray, showMenu: Show, activate: Activate);

        if ((await Open(tailscale)).Outcome != TrayAppLauncher.OpenOutcome.MenuOpened ||
            (await Open(awake)).Outcome != TrayAppLauncher.OpenOutcome.MenuOpened ||
            (await Open(other)).Outcome != TrayAppLauncher.OpenOutcome.WindowActivated ||
            menuCalls != 2 || activationCalls != 1 || nativeTrayCalls != 0) return false;

        // A stale native contract must report failure without changing mode or activating a window.
        var stale = tailscale with { IconGuid = null };
        if (!TrayAppLauncher.PrefersNativeMenu(stale) ||
            TrayAppLauncher.GetContextMenuDispatch(stale) != TrayAppLauncher.ContextMenuDispatch.Unavailable ||
            (await TrayAppLauncher.OpenAsync(stale, anchor, ExposeNativeTray,
                showMenu: (_, _) => false, activate: Activate)).Succeeded ||
            activationCalls != 1 || nativeTrayCalls != 0) return false;

        foreach (var outcome in new[] { ActivationOutcome.NoWindow, ActivationOutcome.WindowGone })
        {
            var result = await TrayAppLauncher.OpenAsync(other, anchor, ExposeNativeTray,
                activate: _ => Task.FromResult(new ActivationResult(outcome, IntPtr.Zero, 1)));
            if (result.Outcome != TrayAppLauncher.OpenOutcome.NativeTrayOpened) return false;
        }
        if (nativeTrayCalls != 2) return false;
        foreach (var outcome in new[] { ActivationOutcome.ForegroundDenied, ActivationOutcome.RestoreFailed,
                     ActivationOutcome.LaunchRequested, ActivationOutcome.DiscoveryFailed })
        {
            var result = await TrayAppLauncher.OpenAsync(other, anchor, ExposeNativeTray,
                activate: _ => Task.FromResult(new ActivationResult(outcome, new IntPtr(42), 2000)));
            if (result.Succeeded || string.IsNullOrWhiteSpace(result.Error) || nativeTrayCalls != 2) return false;
        }
        var failure = await TrayAppLauncher.OpenAsync(other, anchor, () => Task.FromResult(false),
            activate: _ => Task.FromResult(new ActivationResult(ActivationOutcome.NoWindow, IntPtr.Zero, 1)));
        if (failure.Succeeded || failure.Error is null) return false;

        // Waiting for an app must leave the caller free to process more input.
        var completion = new TaskCompletionSource<ActivationResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        var pending = TrayAppLauncher.OpenAsync(other, anchor, ExposeNativeTray, activate: _ => completion.Task);
        if (pending.IsCompleted) return false;
        completion.SetResult(new ActivationResult(ActivationOutcome.Activated, new IntPtr(42), 20));
        if ((await pending).Outcome != TrayAppLauncher.OpenOutcome.WindowActivated || nativeTrayCalls != 2) return false;
        return true;
    }

    private static bool DockModeControlSelfTest()
    {
        var previous = new DockModeStatus(DockMode.Dock, false);
        var recovered = new DockModeStatus(DockMode.NativeTaskbar, false, "Reservation timed out");
        var observed = MenuBarForm.ReconcileDockModeStatus(previous, recovered);
        if (observed.Mode != DockMode.NativeTaskbar || MenuBarForm.DockModeLabel(observed) != "Back to Dock" ||
            !MenuBarForm.CanRequestDockMode(observed)) return false;
        var unreachable = new DockModeStatus(DockMode.Dock, false, "Pipe unavailable", IsReachable: false);
        observed = MenuBarForm.ReconcileDockModeStatus(observed, unreachable);
        if (observed.Mode != DockMode.NativeTaskbar || MenuBarForm.CanRequestDockMode(observed)) return false;
        observed = MenuBarForm.ReconcileDockModeStatus(observed, new DockModeStatus(DockMode.Dock, false));
        if (MenuBarForm.DockModeLabel(observed) != "Windows tray" || !MenuBarForm.CanRequestDockMode(observed)) return false;
        if (MenuBarForm.DockModeLabel(null) != "Windows tray" ||
            MenuBarForm.DockModeLabel(new DockModeStatus(DockMode.Dock, false)) != "Windows tray" ||
            MenuBarForm.DockModeLabel(new DockModeStatus(DockMode.NativeTaskbar, false)) != "Back to Dock") return false;
        var snapshot = BuildQaSnapshot(BuildQaTrayApps(Environment.ProcessPath ?? string.Empty, 11));
        foreach (var mode in new[] { DockMode.Dock, DockMode.NativeTaskbar })
        foreach (var scale in new[] { 1F, 1.5F, 2F })
        foreach (var width in new[] { 800, 1280 })
        {
            var valid = false;
            using var frame = MenuBarForm.RenderOffscreen(snapshot, width, scale, mode, hits =>
            {
                valid = hits.Count >= 9 && hits.All(hit => hit.Left >= 0 && hit.Right <= width && hit.Width > 0) &&
                    !hits.Where((hit, index) => hits.Skip(index + 1).Any(hit.IntersectsWith)).Any();
            });
            if (valid) continue;
            Console.Error.WriteLine($"FAIL: mode control overlap or missing hit at {width}px, scale {scale}, {mode}.");
            return false;
        }
        return true;
    }

    private static bool TrayIconCacheSelfTest()
    {
        var firstSnapshot = new byte[] { 0, 1, 2, 3, 4 };
        var changedSnapshot = new byte[] { 0, 1, 2, 3, 5 };
        var firstIdentity = TrayIconCache.GetIconSnapshotIdentity(firstSnapshot);
        var changedIdentity = TrayIconCache.GetIconSnapshotIdentity(changedSnapshot);
        var executableIdentity = TrayIconCache.GetSourceIdentity(
            Path.Combine(Path.GetTempPath(), "MacMakeover", "missing-tray-app.exe"));
        var firstSource = TrayIconCache.BuildSourceIdentity(executableIdentity, firstIdentity);
        var changedSource = TrayIconCache.BuildSourceIdentity(executableIdentity, changedIdentity);
        var capturedSource = TrayIconCache.GetIconSourceIdentity(new TrayAppSnapshot(
            "missing",
            "Missing",
            Path.Combine(Path.GetTempPath(), "MacMakeover", "missing-tray-app.exe"),
            false,
            firstIdentity));

        var sourceIdentityChecksPassed = firstIdentity.Length > 0 &&
                                         !firstIdentity.Equals(changedIdentity, StringComparison.OrdinalIgnoreCase) &&
                                         !firstSource.Equals(changedSource, StringComparison.OrdinalIgnoreCase) &&
                                         capturedSource.Equals(firstSource, StringComparison.OrdinalIgnoreCase) &&
                                         TrayIconCache.ShouldRefresh(firstSource, changedSource) &&
                                         !TrayIconCache.ShouldRefresh(firstSource, firstSource);
        if (!sourceIdentityChecksPassed)
        {
            Console.Error.WriteLine("FAIL: tray icon source identity checks.");
            return false;
        }
        return TrayIconCacheAsyncSelfTest();
    }

    private static bool TrayIconCacheAsyncSelfTest()
    {
        var tests = new (string Name, Func<bool> Run)[]
        {
            ("cached Get and delayed UI dispatch", TrayIconCacheCachedGetSelfTest),
            ("matching and stale queue update with bounded churn", TrayIconCacheQueueSelfTest),
            ("last-good icon and failed-load retry", TrayIconCacheFailureSelfTest),
            ("dispatch failure backoff", TrayIconCacheDispatchFailureSelfTest),
            ("stale callback request identity", TrayIconCacheStaleDispatchCallbackSelfTest),
            ("dispose during blocked icon load", TrayIconCacheDisposeSelfTest),
            ("dispose with undrained UI completion", TrayIconCacheUndrainedDispatchDisposeSelfTest)
        };
        foreach (var test in tests)
        {
            try
            {
                if (test.Run()) continue;
                Console.Error.WriteLine($"FAIL: tray icon cache {test.Name}.");
                return false;
            }
            catch (Exception exception)
            {
                Console.Error.WriteLine($"FAIL: tray icon cache {test.Name}: {exception}");
                return false;
            }
        }
        return true;
    }

    private static bool TrayIconCacheCachedGetSelfTest()
    {
        var posted = new ConcurrentQueue<Action>();
        using var loaderStarted = new ManualResetEventSlim();
        using var releaseLoader = new ManualResetEventSlim();
        var loadCount = 0;
        using var cache = new TrayIconCache(
            posted.Enqueue,
            _ =>
            {
                Interlocked.Increment(ref loadCount);
                loaderStarted.Set();
                releaseLoader.Wait(TimeSpan.FromSeconds(5));
                return new Bitmap(4, 4);
            },
            maximumConcurrentLoads: 1);
        var app = TestTrayApp("cache", "source-a");
        if (cache.Get(app) is not null || !loaderStarted.Wait(TimeSpan.FromSeconds(5))) return false;
        for (var index = 0; index < 8; index++) _ = cache.Get(app);
        if (loadCount != 1) return false;

        releaseLoader.Set();
        if (!WaitUntil(() => !posted.IsEmpty)) return false;
        // BeginInvoke has accepted the result, but the UI has not drained it. Repeated
        // paints must still coalesce against the in-flight request.
        for (var index = 0; index < 8; index++) _ = cache.Get(app);
        if (loadCount != 1 || cache.PendingCompletionCount != 1 || cache.ActiveCount != 1) return false;
        if (!RunPosted(posted)) return false;
        var image = cache.Get(app);
        if (image is null || loadCount != 1) return false;
        for (var index = 0; index < 8; index++)
        {
            if (!ReferenceEquals(cache.Get(app), image)) return false;
        }
        return loadCount == 1;
    }

    private static bool TrayIconCacheQueueSelfTest()
    {
        var posted = new ConcurrentQueue<Action>();
        var loadedSources = new ConcurrentQueue<string>();
        using var blockerStarted = new ManualResetEventSlim();
        using var releaseBlocker = new ManualResetEventSlim();
        using var cache = new TrayIconCache(
            posted.Enqueue,
            app =>
            {
                loadedSources.Enqueue($"{app.Key}:{app.IconSourceIdentity}");
                if (app.Key == "block")
                {
                    blockerStarted.Set();
                    releaseBlocker.Wait(TimeSpan.FromSeconds(5));
                }
                return new Bitmap(4, 4);
            },
            maximumConcurrentLoads: 1,
            maximumQueuedLoads: 2);

        var blocker = TestTrayApp("block", "block-source");
        var matching = TestTrayApp("matching", "matching-source");
        var stale = TestTrayApp("stale", "stale-old");
        cache.UpdateSnapshot([blocker, matching, stale]);
        if (cache.Get(blocker) is not null || !blockerStarted.Wait(TimeSpan.FromSeconds(5))) return false;
        _ = cache.Get(matching);
        cache.UpdateSnapshot([blocker, matching]);
        _ = cache.Get(matching);
        if (cache.QueuedCount != 1) return false; // The matching queued request survives the snapshot.

        for (var index = 0; index < 100; index++)
        {
            var transient = TestTrayApp($"transient-{index}", $"source-{index}");
            cache.UpdateSnapshot([blocker, matching, transient]);
            _ = cache.Get(transient);
            if (cache.QueuedCount > 2) return false;
            cache.UpdateSnapshot([blocker, matching]);
            if (cache.QueuedCount != 1) return false;
        }

        cache.UpdateSnapshot([blocker, matching, stale]);
        _ = cache.Get(stale);
        if (cache.QueuedCount != 2) return false;
        var currentStale = stale with { IconSourceIdentity = "stale-new" };
        cache.UpdateSnapshot([blocker, matching, currentStale]);
        _ = cache.Get(stale); // An overflow snapshot from before the update cannot roll identity backward.
        if (cache.QueuedCount != 1) return false;
        _ = cache.Get(currentStale);
        if (cache.QueuedCount != 2) return false;
        cache.UpdateSnapshot([blocker, matching, currentStale]); // Matching request remains; stale one is retained by new identity.
        if (cache.QueuedCount != 2) return false;

        releaseBlocker.Set();
        if (!RunPosted(posted)) return false;
        if (!RunPosted(posted)) return false;
        if (!RunPosted(posted)) return false;

        var loaded = loadedSources.ToArray();
        return cache.QueuedCount == 0 && cache.ActiveCount == 0 &&
               loaded.Contains("block:block-source") &&
               loaded.Contains("matching:matching-source") &&
               loaded.Contains("stale:stale-new") &&
               !loaded.Contains("stale:stale-old") &&
               !loaded.Any(source => source.StartsWith("transient-", StringComparison.Ordinal));
    }

    private static bool TrayIconCacheFailureSelfTest()
    {
        var posted = new ConcurrentQueue<Action>();
        var now = DateTime.UtcNow;
        var loadCount = 0;
        using var cache = new TrayIconCache(
            posted.Enqueue,
            app =>
            {
                Interlocked.Increment(ref loadCount);
                return app.IconSourceIdentity == "good-source" ? new Bitmap(4, 4) : null;
            },
            maximumConcurrentLoads: 1,
            failureRetryDelay: TimeSpan.FromSeconds(1),
            utcNow: () => now);
        var good = TestTrayApp("failure", "good-source");
        _ = cache.Get(good);
        if (!RunPosted(posted)) return false;
        var lastGood = cache.Get(good);
        if (lastGood is null || loadCount != 1) return false;

        var bad = good with { IconSourceIdentity = "failed-source" };
        if (!ReferenceEquals(cache.Get(bad), lastGood) || !RunPosted(posted)) return false;
        for (var index = 0; index < 12; index++)
        {
            if (!ReferenceEquals(cache.Get(bad), lastGood)) return false;
        }
        if (loadCount != 2) return false;

        now += TimeSpan.FromSeconds(2);
        _ = cache.Get(bad);
        if (!RunPosted(posted) || loadCount != 3) return false;
        return ReferenceEquals(cache.Get(bad), lastGood) && loadCount == 3;
    }

    private static bool TrayIconCacheDispatchFailureSelfTest()
    {
        var loadCount = 0;
        var postCount = 0;
        var now = DateTime.UtcNow;
        var images = new ConcurrentBag<Bitmap>();
        using var cache = new TrayIconCache(
            _ =>
            {
                Interlocked.Increment(ref postCount);
                throw new InvalidOperationException("Test dispatcher rejected the callback.");
            },
            _ =>
            {
                Interlocked.Increment(ref loadCount);
                var bitmap = new Bitmap(4, 4);
                images.Add(bitmap);
                return bitmap;
            },
            maximumConcurrentLoads: 1,
            failureRetryDelay: TimeSpan.FromSeconds(1),
            utcNow: () => now);
        var app = TestTrayApp("dispatch", "dispatch-source");
        _ = cache.Get(app);
        if (!WaitUntil(() => cache.ActiveCount == 0 && cache.PendingCompletionCount == 0 &&
                             images.Count == 1 && images.All(IsBitmapDisposed))) return false;
        _ = cache.Get(app);
        if (loadCount != 1 || postCount != 1) return false;
        now += TimeSpan.FromSeconds(2);
        _ = cache.Get(app);
        if (!WaitUntil(() => cache.ActiveCount == 0 && cache.PendingCompletionCount == 0)) return false;
        return WaitUntil(() => loadCount == 2 && postCount == 2 && images.Count == 2 && images.All(IsBitmapDisposed));
    }

    private static bool TrayIconCacheStaleDispatchCallbackSelfTest()
    {
        var posted = new ConcurrentQueue<Action>();
        var loadCount = 0;
        var postCount = 0;
        var now = DateTime.UtcNow;
        Bitmap? first = null;
        Bitmap? second = null;
        var cache = new TrayIconCache(
            action =>
            {
                posted.Enqueue(action);
                if (Interlocked.Increment(ref postCount) == 1)
                    throw new InvalidOperationException("The first callback is queued, then rejected.");
            },
            _ =>
            {
                var bitmap = new Bitmap(4, 4);
                if (Interlocked.Increment(ref loadCount) == 1) Interlocked.Exchange(ref first, bitmap);
                else Interlocked.Exchange(ref second, bitmap);
                return bitmap;
            },
            maximumConcurrentLoads: 1,
            failureRetryDelay: TimeSpan.FromSeconds(1),
            utcNow: () => now);
        var app = TestTrayApp("stale-dispatch", "same-source");
        try
        {
            cache.UpdateSnapshot([app]);
            _ = cache.Get(app);
            if (!WaitUntil(() => cache.ActiveCount == 0 && cache.PendingCompletionCount == 0 &&
                                 postCount == 1 && first is { } firstImage && IsBitmapDisposed(firstImage)))
                return false;

            now += TimeSpan.FromSeconds(2);
            _ = cache.Get(app);
            if (!WaitUntil(() => cache.PendingCompletionCount == 1 && postCount == 2 && second is not null))
                return false;
            if (!RunPosted(posted)) return false; // This exact request was already abandoned.
            if (cache.ActiveCount != 1 || cache.PendingCompletionCount != 1 ||
                first is not { } disposedFirst || !IsBitmapDisposed(disposedFirst) ||
                second is not { } pendingSecond || IsBitmapDisposed(pendingSecond))
            {
                return false;
            }

            if (!RunPosted(posted)) return false;
            return ReferenceEquals(cache.Get(app), second) &&
                   cache.ActiveCount == 0 && cache.PendingCompletionCount == 0 && loadCount == 2;
        }
        finally
        {
            cache.Dispose();
        }
    }

    private static bool TrayIconCacheDisposeSelfTest()
    {
        var posts = 0;
        using var loaderStarted = new ManualResetEventSlim();
        using var releaseLoader = new ManualResetEventSlim();
        Bitmap? loadedImage = null;
        using var cache = new TrayIconCache(
            _ => Interlocked.Increment(ref posts),
            _ =>
            {
                loaderStarted.Set();
                releaseLoader.Wait(TimeSpan.FromSeconds(5));
                var bitmap = new Bitmap(4, 4);
                Interlocked.Exchange(ref loadedImage, bitmap);
                return bitmap;
            },
            maximumConcurrentLoads: 1);
        _ = cache.Get(TestTrayApp("dispose", "dispose-source"));
        if (!loaderStarted.Wait(TimeSpan.FromSeconds(5))) return false;
        cache.Dispose();
        releaseLoader.Set();
        if (!WaitUntil(() => loadedImage is { } image && cache.ActiveCount == 0 && IsBitmapDisposed(image))) return false;
        return posts == 0;
    }

    private static bool TrayIconCacheUndrainedDispatchDisposeSelfTest()
    {
        var posted = new ConcurrentQueue<Action>();
        Bitmap? loadedImage = null;
        using var cache = new TrayIconCache(
            posted.Enqueue,
            _ =>
            {
                var bitmap = new Bitmap(4, 4);
                Interlocked.Exchange(ref loadedImage, bitmap);
                return bitmap;
            },
            maximumConcurrentLoads: 1);
        _ = cache.Get(TestTrayApp("undrained", "undrained-source"));
        if (!WaitUntil(() => cache.PendingCompletionCount == 1 && !posted.IsEmpty)) return false;
        cache.Dispose();
        if (cache.PendingCompletionCount != 0 || loadedImage is null || !IsBitmapDisposed(loadedImage)) return false;
        return posted.TryDequeue(out var lateCallback) && InvokeSafely(lateCallback);
    }

    private static TrayAppSnapshot TestTrayApp(string key, string identity) =>
        new(key, key, $"C:\\Apps\\{key}.exe", false, IconSourceIdentity: identity);

    private static bool WaitUntil(Func<bool> condition) => SpinWait.SpinUntil(condition, 5000);

    private static bool RunPosted(ConcurrentQueue<Action> posted)
    {
        Action? action = null;
        if (!SpinWait.SpinUntil(() => posted.TryDequeue(out action), 5000) || action is null) return false;
        return InvokeSafely(action);
    }

    private static bool InvokeSafely(Action action)
    {
        try { action(); return true; }
        catch { return false; }
    }

    private static bool IsBitmapDisposed(Bitmap bitmap)
    {
        try { _ = bitmap.GetPixel(0, 0); return false; }
        catch (ArgumentException) { return true; }
        catch (ObjectDisposedException) { return true; }
        catch (InvalidOperationException) { return false; } // GDI+ may briefly report the image busy during disposal.
    }

    private static bool TrayLayoutSelfTest()
    {
        var normal = MenuBarForm.ComputeTrayLayout(
            leftBoundary: 220,
            networkLeft: 620,
            appCount: 11,
            appSlotWidth: 24,
            overflowButtonWidth: 30);
        if (normal.VisibleCount != MenuBarForm.MaximumInlineTrayApps || normal.OverflowCount != 5 || !normal.HasOverflow)
            return false;

        var sixApps = MenuBarForm.ComputeTrayLayout(220, 620, 6, 24, 30);
        if (sixApps.VisibleCount != 6 || sixApps.OverflowCount != 0 || sixApps.HasOverflow) return false;

        var narrow = MenuBarForm.ComputeTrayLayout(
            leftBoundary: 220,
            networkLeft: 340,
            appCount: 11,
            appSlotWidth: 24,
            overflowButtonWidth: 30);
        if (!narrow.HasOverflow || narrow.VisibleCount + narrow.OverflowCount != 11 ||
            narrow.OverflowButtonWidth != 30)
        {
            return false;
        }

        var highDpi = MenuBarForm.ComputeTrayLayout(
            leftBoundary: 320,
            networkLeft: 720,
            appCount: 11,
            appSlotWidth: 48,
            overflowButtonWidth: 60);
        if (!highDpi.HasOverflow || highDpi.VisibleCount + highDpi.OverflowCount != 11 ||
            highDpi.VisibleCount * 48 + highDpi.OverflowButtonWidth > 400)
        {
            return false;
        }

        var many = MenuBarForm.ComputeTrayLayout(
            leftBoundary: 220,
            networkLeft: 620,
            appCount: 32,
            appSlotWidth: 24,
            overflowButtonWidth: 30);
        return many.HasOverflow &&
               many.VisibleCount == MenuBarForm.MaximumInlineTrayApps &&
               many.VisibleCount + many.OverflowCount == 32 &&
               MenuBarForm.ComputeTrayLayout(100, 100, 5, 24, 30).OverflowButtonWidth >= 4 &&
               MenuBarForm.ComputeTrayLayout(10, 100, 0, 24, 30) == new TrayLayout(0, 0, 0);
    }

    private static bool ManagedDisposeSelfTest()
    {
        var state = 0;
        return MenuBarForm.BeginManagedDispose(ref state) &&
               !MenuBarForm.BeginManagedDispose(ref state);
    }

    private static bool DisplayRebuildSelfTest() =>
        DisplayRebuildPolicy.DebounceMilliseconds >= 100 &&
        DisplayRebuildPolicy.ShouldHandleDisplayChange(disposed: false, dispatcherAvailable: true) &&
        !DisplayRebuildPolicy.ShouldHandleDisplayChange(disposed: false, dispatcherAvailable: false) &&
        !DisplayRebuildPolicy.ShouldHandleDisplayChange(disposed: true, dispatcherAvailable: true) &&
        DisplayRebuildPolicy.IsUiThread(uiThreadId: 7, currentThreadId: 7) &&
        !DisplayRebuildPolicy.IsUiThread(uiThreadId: 7, currentThreadId: 8) &&
        DisplayRebuildPolicy.Decide(disposed: false, pending: false) == DisplayRebuildAction.Schedule &&
        DisplayRebuildPolicy.Decide(disposed: true, pending: false) == DisplayRebuildAction.Ignore &&
        DisplayRebuildPolicy.Decide(disposed: false, pending: true) == DisplayRebuildAction.Rebuild;

    private static bool AppBarRegistrationSelfTest()
    {
        if (MenuBarForm.IsAppBarRegistrationAccepted(UIntPtr.Zero)) return false;
        if (!MenuBarForm.IsAppBarRegistrationAccepted((UIntPtr)1)) return false;
        if (!MenuBarForm.IsAppBarRegistrationAccepted(new UIntPtr(42))) return false;

        // Already registered: one reassert PositionAppBar.
        if (MenuBarForm.DecideStartupReassertFollowUp(wasRegistered: true, isRegistered: true) !=
            MenuBarForm.StartupReassertFollowUp.PositionAppBar)
        {
            return false;
        }

        // Retry ABM_NEW succeeded: RegisterAppBar already positioned once — no second call.
        if (MenuBarForm.DecideStartupReassertFollowUp(wasRegistered: false, isRegistered: true) !=
            MenuBarForm.StartupReassertFollowUp.None)
        {
            return false;
        }

        // ABM_NEW still failed: visible DPI bounds only, never ABM_SETPOS.
        if (MenuBarForm.DecideStartupReassertFollowUp(wasRegistered: false, isRegistered: false) !=
            MenuBarForm.StartupReassertFollowUp.ApplyVisibleBoundsOnly)
        {
            return false;
        }

        // Registered flag lost without a new reservation: fall back to visible bounds.
        if (MenuBarForm.DecideStartupReassertFollowUp(wasRegistered: true, isRegistered: false) !=
            MenuBarForm.StartupReassertFollowUp.ApplyVisibleBoundsOnly)
        {
            return false;
        }

        var bounds = MenuBarForm.ComputeTopBarBounds(new Rectangle(100, 200, 1920, 1080), 30);
        if (bounds != new Rectangle(100, 200, 1920, 30) ||
            MenuBarForm.ComputeTopBarBounds(new Rectangle(0, 0, 1280, 800), 0) !=
                new Rectangle(0, 0, 1280, 1))
        {
            return false;
        }

        foreach (var (scale, expectedReservationHeight) in new[]
                 {
                     (1F, 29),
                     (1.25F, 36),
                     (1.5F, 43),
                     (2F, 57)
                 })
        {
            var visibleHeight = MenuBarForm.ScaleLogical(MenuBarForm.LogicalHeight, scale);
            if (MenuBarForm.ComputeAppBarReservationHeight(visibleHeight) != expectedReservationHeight)
            {
                return false;
            }

            var reserved = new Rectangle(0, 0, 1920, expectedReservationHeight);
            if (MenuBarForm.ComputeVisibleBounds(reserved, visibleHeight) !=
                new Rectangle(0, 0, 1920, visibleHeight))
            {
                return false;
            }
        }

        return true;
    }

    private static bool RenderedNotificationTokenSelfTest()
    {
        var trays = new[]
        {
            new TrayAppSnapshot("key-a", "Awake & Available", @"C:\Apps\Awake.exe", true),
            new TrayAppSnapshot("key-b", "Other", @"C:\Apps\Other.exe", false)
        };
        var baseline = SystemSnapshot.Empty with
        {
            CpuPercent = 12,
            UsedMemoryGb = 8.4,
            TotalMemoryGb = 16.0,
            DownloadBytesPerSecond = 1500,
            UploadBytesPerSecond = 500,
            BatteryPercent = 77,
            OnAcPower = false,
            Charging = false,
            PowerMode = PowerModeKind.Balanced,
            Connection = ConnectionKind.Wifi,
            ConnectionName = "Wi-Fi",
            ActiveApp = "Notepad",
            TrayApps = trays,
            AiUsage = new AiProviderUsageSnapshot(
                new AiProviderUsageValue(
                    true,
                    18,
                    new DateTimeOffset(2026, 8, 14, 12, 0, 0, TimeSpan.Zero),
                    string.Empty),
                new AiProviderUsageValue(
                    true,
                    64,
                    new DateTimeOffset(2026, 8, 14, 12, 0, 0, TimeSpan.Zero),
                    string.Empty),
                new AiProviderUsageValue(
                    true,
                    36,
                    new DateTimeOffset(2026, 8, 18, 13, 45, 0, TimeSpan.Zero),
                    string.Empty),
                new AiProviderUsageValue(
                    true,
                    7,
                    new DateTimeOffset(2026, 8, 14, 12, 0, 0, TimeSpan.Zero),
                    string.Empty))
        };
        var minuteA = new DateTime(2026, 7, 30, 14, 5, 10);
        var minuteALater = new DateTime(2026, 7, 30, 14, 5, 59);
        var minuteB = new DateTime(2026, 7, 30, 14, 6, 0);
        var tokenA = SystemStateProvider.BuildRenderedNotificationToken(baseline, minuteA);
        var tokenSameMinute = SystemStateProvider.BuildRenderedNotificationToken(baseline, minuteALater);
        var tokenNextMinute = SystemStateProvider.BuildRenderedNotificationToken(baseline, minuteB);
        var hidden = baseline with { AiHidden = true };
        var hiddenToken = SystemStateProvider.BuildRenderedNotificationToken(hidden, minuteA);
        if (hiddenToken == tokenA ||
            SystemStateProvider.BuildRenderedNotificationToken(hidden with { AiUsage = AiProviderUsageSnapshot.Empty }, minuteA) != hiddenToken ||
            SystemStateProvider.BuildRenderedNotificationToken(hidden with { AiHidden = false }, minuteA) != tokenA)
        {
            return false;
        }

        // Identical rendered state within the same minute must suppress Changed.
        if (tokenA != tokenSameMinute) return false;
        if (SystemStateProvider.NotificationTokenChanged(tokenA, tokenSameMinute)) return false;

        // Clock advances at minute resolution so date/time still repaints.
        if (tokenA == tokenNextMinute) return false;
        if (!SystemStateProvider.NotificationTokenChanged(tokenA, tokenNextMinute)) return false;

        // Network buckets match FormatRate thresholds (B / K / M).
        if (SystemStateProvider.FormatNetworkRate(500) != "500B") return false;
        if (SystemStateProvider.FormatNetworkRate(1023) != "1023B") return false;
        if (SystemStateProvider.FormatNetworkRate(1024) != "1K") return false;
        if (SystemStateProvider.FormatNetworkRate(1535) != "1K") return false;
        if (SystemStateProvider.FormatNetworkRate(1536) != "2K") return false;
        if (SystemStateProvider.FormatNetworkRate(1024L * 1024L) != "1.0M") return false;
        if (SystemStateProvider.FormatNetworkRate(1024L * 1024L + 40L * 1024L) != "1.0M") return false;
        if (SystemStateProvider.FormatNetworkRate(1024L * 1024L + 60L * 1024L) != "1.1M") return false;

        var sameKBucket = baseline with { DownloadBytesPerSecond = 1024, UploadBytesPerSecond = 0 };
        var sameKBucketAlt = baseline with { DownloadBytesPerSecond = 1535, UploadBytesPerSecond = 0 };
        if (SystemStateProvider.BuildRenderedNotificationToken(sameKBucket, minuteA) !=
            SystemStateProvider.BuildRenderedNotificationToken(sameKBucketAlt, minuteA))
        {
            return false;
        }

        var nextKBucket = baseline with { DownloadBytesPerSecond = 1536, UploadBytesPerSecond = 0 };
        if (SystemStateProvider.BuildRenderedNotificationToken(sameKBucket, minuteA) ==
            SystemStateProvider.BuildRenderedNotificationToken(nextKBucket, minuteA))
        {
            return false;
        }

        // CPU integer, memory rounding, active app, tray list, battery/power/connection.
        if (SystemStateProvider.BuildRenderedNotificationToken(baseline with { CpuPercent = 13 }, minuteA) == tokenA)
            return false;
        if (SystemStateProvider.BuildRenderedNotificationToken(baseline with { UsedMemoryGb = 8.6 }, minuteA) == tokenA)
            return false;
        // 8.4 and 8.4... still round to the same painted "8".
        if (SystemStateProvider.BuildRenderedNotificationToken(baseline with { UsedMemoryGb = 8.4 }, minuteA) != tokenA)
            return false;
        if (SystemStateProvider.BuildRenderedNotificationToken(baseline with { ActiveApp = "Paint" }, minuteA) == tokenA)
            return false;
        if (SystemStateProvider.BuildRenderedNotificationToken(baseline with { BatteryPercent = 76 }, minuteA) == tokenA)
            return false;
        if (SystemStateProvider.BuildRenderedNotificationToken(baseline with { OnAcPower = true }, minuteA) == tokenA)
            return false;
        if (SystemStateProvider.BuildRenderedNotificationToken(baseline with { Charging = true }, minuteA) == tokenA)
            return false;
        if (SystemStateProvider.BuildRenderedNotificationToken(baseline with { PowerMode = PowerModeKind.Performance }, minuteA) == tokenA)
            return false;
        if (SystemStateProvider.BuildRenderedNotificationToken(baseline with { Connection = ConnectionKind.Ethernet }, minuteA) == tokenA)
            return false;
        if (SystemStateProvider.BuildRenderedNotificationToken(baseline with { ConnectionName = "Ethernet" }, minuteA) == tokenA)
            return false;
        if (SystemStateProvider.BuildRenderedNotificationToken(
                baseline with { TrayApps = trays.Take(1).ToArray() }, minuteA) == tokenA)
        {
            return false;
        }
        var trayIconSourceChanged = baseline with
        {
            TrayApps = [trays[0] with { IconSourceIdentity = "updated-icon-source" }, trays[1]]
        };
        if (SystemStateProvider.BuildRenderedNotificationToken(trayIconSourceChanged, minuteA) == tokenA)
            return false;

        // Memory paint uses :0; 8.49 still paints as 8 while 8.5 paints as 9.
        var memoryEight = baseline with { UsedMemoryGb = 8.49 };
        var memoryNine = baseline with { UsedMemoryGb = 8.5 };
        if (SystemStateProvider.BuildRenderedNotificationToken(memoryEight, minuteA) !=
            SystemStateProvider.BuildRenderedNotificationToken(baseline with { UsedMemoryGb = 8.0 }, minuteA))
        {
            return false;
        }
        if (SystemStateProvider.BuildRenderedNotificationToken(memoryEight, minuteA) ==
            SystemStateProvider.BuildRenderedNotificationToken(memoryNine, minuteA))
        {
            return false;
        }

        // Provider values are integer paint values; reset metadata alone does not
        // invalidate the bar, while an actually painted value or availability does.
        var sameCodexValueNewWindow = baseline with
        {
            AiUsage = baseline.AiUsage with
            {
                Codex = baseline.AiUsage.Codex with
                {
                    WindowResetAtUtc = baseline.AiUsage.Codex.WindowResetAtUtc!.Value.AddDays(7)
                }
            }
        };
        if (SystemStateProvider.BuildRenderedNotificationToken(sameCodexValueNewWindow, minuteA) != tokenA)
            return false;
        if (SystemStateProvider.BuildRenderedNotificationToken(
                baseline with
                {
                    AiUsage = baseline.AiUsage with
                    {
                        Codex = baseline.AiUsage.Codex with { UsedPercent = 19 }
                    }
                }, minuteA) == tokenA)
        {
            return false;
        }
        if (SystemStateProvider.BuildRenderedNotificationToken(
                baseline with
                {
                    AiUsage = baseline.AiUsage with
                    {
                        Grok = baseline.AiUsage.Grok with { UsedPercent = 37 }
                    }
                }, minuteA) == tokenA)
        {
            return false;
        }
        if (SystemStateProvider.BuildRenderedNotificationToken(
                baseline with
                {
                    AiUsage = baseline.AiUsage with
                    {
                        Gemini = AiProviderUsageValue.Unavailable("test")
                    }
                }, minuteA) == tokenA)
        {
            return false;
        }
        if (SystemStateProvider.BuildRenderedNotificationToken(
                baseline with
                {
                    AiUsage = baseline.AiUsage with
                    {
                        Claude = AiProviderUsageValue.Unavailable("test")
                    }
                }, minuteA) == tokenA)
        {
            return false;
        }

        return true;
    }

    private static bool ProviderUsageSelfTest()
    {
        // A completed reply with no weekly window must end the request rather
        // than keeping the app-server alive until the 12-second timeout.
        if (!CodexUsageReader.IsCompletedRateLimitResponse("""{"id":2,"result":{"rateLimits":null}}""") ||
            !CodexUsageReader.IsCompletedRateLimitResponse("""{"id":2,"error":{"code":-1}}""") ||
            CodexUsageReader.IsCompletedRateLimitResponse("""{"id":1,"result":{}}""") ||
            CodexUsageReader.IsCompletedRateLimitResponse("""{"method":"notification"}""") ||
            CodexUsageReader.IsCompletedRateLimitResponse("[]") ||
            CodexUsageReader.IsCompletedRateLimitResponse("invalid"))
            return false;
        var now = new DateTimeOffset(2026, 8, 13, 12, 0, 0, TimeSpan.Zero);
        var weeklyReset = now.AddDays(4).ToUnixTimeSeconds();
        var response = """
            {
              "id": 2,
              "result": {
                "rateLimits": {
                  "primary": { "usedPercent": 18, "windowDurationMins": 300, "resetsAt": __RESET__ },
                  "secondary": { "remainingPercent": 40, "windowDurationMins": 10080, "resetsAt": __RESET__ }
                }
              }
            }
            """.Replace("__RESET__", weeklyReset.ToString(System.Globalization.CultureInfo.InvariantCulture));
        if (!CodexUsageParser.TryParseWeeklySample(response, now, out var sample) ||
            sample.UsedPercent != 60 ||
            sample.WindowDurationMinutes != AiProviderUsagePolicy.WeeklyWindowMinutes ||
            sample.WindowResetAtUtc != now.AddDays(4))
        {
            return false;
        }

        var mappedResponse = """
            {
              "id": 2,
              "result": {
                "rateLimits": { "primary": { "usedPercent": 1, "windowDurationMins": 300 } },
                "rateLimitsByLimitId": {
                  "codex": {
                    "primary": { "usedPercent": 140, "windowDurationMins": 10080, "resetsAt": __RESET__ }
                  }
                }
              }
            }
            """.Replace("__RESET__", weeklyReset.ToString(System.Globalization.CultureInfo.InvariantCulture));
        if (!CodexUsageParser.TryParseWeeklySample(mappedResponse, now, out var clamped) ||
            clamped.UsedPercent != 100)
        {
            return false;
        }

        var remainingResponse = """
            {"id":2,"result":{"rateLimits":{"primary":{"remainingPercent":140,"windowDurationMins":10080,"resetsAt":__RESET__}}}}
            """.Replace("__RESET__", weeklyReset.ToString(System.Globalization.CultureInfo.InvariantCulture));
        if (!CodexUsageParser.TryParseWeeklySample(remainingResponse, now, out var remaining) ||
            remaining.UsedPercent != 0)
        {
            return false;
        }

        var expiredReset = now.AddMinutes(-1).ToUnixTimeSeconds();
        var expiredResponse = """
            {"id":2,"result":{"rateLimits":{"primary":{"usedPercent":50,"windowDurationMins":10080,"resetsAt":__RESET__}}}}
            """.Replace("__RESET__", expiredReset.ToString(System.Globalization.CultureInfo.InvariantCulture));
        if (CodexUsageParser.TryParseWeeklySample(expiredResponse, now, out _)) return false;

        var claudeOutput = """
            Current session: 0% used
            Current week (all models): 30% used · resets Aug 17, 6:59am (Europe/London)
            """;
        if (!ClaudeUsageParser.TryParseWeeklySample(claudeOutput, now, out var claudeSample) ||
            claudeSample.UsedPercent != 30 ||
            claudeSample.WindowDurationMinutes != AiProviderUsagePolicy.WeeklyWindowMinutes ||
            claudeSample.WindowResetAtUtc != new DateTimeOffset(2026, 8, 17, 5, 59, 0, TimeSpan.Zero) ||
            new AiProviderUsageValue(
                true,
                claudeSample.UsedPercent,
                claudeSample.WindowResetAtUtc,
                string.Empty).RenderedText != "30%")
        {
            return false;
        }
        if (ClaudeUsageParser.TryParseWeeklySample("Current session: 30% used", now, out _))
        {
            return false;
        }
        if (ClaudeUsageParser.TryParseWeeklySample(
                "Current week (all models): 30% used · resets Aug 17, 6:59am (Not/AZone)",
                now,
                out _))
        {
            return false;
        }
        if (ClaudeUsageParser.TryParseWeeklySample(
                "Current week (all models): 30% used · resets Aug 12, 6:59am (Europe/London)",
                now,
                out _))
        {
            return false;
        }
        var yearRolloverNow = new DateTimeOffset(2026, 12, 31, 23, 30, 0, TimeSpan.Zero);
        if (!ClaudeUsageParser.TryParseWeeklySample(
                "Current week (all models): 30% used · resets Jan 1, 1:30am (Europe/London)",
                yearRolloverNow,
                out var rolloverSample) ||
            rolloverSample.WindowResetAtUtc != new DateTimeOffset(2027, 1, 1, 1, 30, 0, TimeSpan.Zero))
        {
            return false;
        }
        // Regression: the live MenuBar rendered "—" because Claude Code's UTF-8 middle
        // dot (0xC2 0xB7) was decoded with the console-less process' default codepage
        // and arrived as "Â·". Keep accepting historical text samples as well as
        // the OAuth JSON used by the current reader.
        if (!ClaudeUsageParser.TryParseWeeklySample(
                "Current week (all models): 33% used Â· resets Aug 17, 6:59am (Europe/London)",
                now,
                out var mojibakeSample) ||
            mojibakeSample.UsedPercent != 33 ||
            mojibakeSample.WindowResetAtUtc != new DateTimeOffset(2026, 8, 17, 5, 59, 0, TimeSpan.Zero))
        {
            return false;
        }
        var claudeJson = """{"seven_day":{"utilization":33.9,"resets_at":"2026-08-17T05:59:00Z"}}""";
        if (!ClaudeUsageParser.TryParseWeeklyJson(claudeJson, now, out var oauthSample) ||
            oauthSample.UsedPercent != 33 || oauthSample.WindowResetAtUtc != mojibakeSample.WindowResetAtUtc ||
            ClaudeUsageParser.TryParseWeeklyJson(claudeJson.Replace("33.9", "null"), now, out _) ||
            ClaudeUsageParser.TryParseWeeklyJson(claudeJson, now.AddDays(7), out _) ||
            ClaudeUsageParser.TryParseWeeklyJson("{}", now, out _))
            return false;
        var grokResponse = """
            {
              "jsonrpc": "2.0",
              "id": 2,
              "result": {
                "config": {
                  "creditUsagePercent": 36.9,
                  "currentPeriod": {
                    "type": "USAGE_PERIOD_TYPE_WEEKLY",
                    "start": "2026-08-11T13:45:00Z",
                    "end": "2026-08-18T13:45:00Z"
                  }
                }
              }
            }
            """;
        if (!GrokUsageParser.TryParseWeeklySample(grokResponse, now, out var grokSample) ||
            grokSample.UsedPercent != 36 ||
            grokSample.WindowDurationMinutes != AiProviderUsagePolicy.WeeklyWindowMinutes ||
            grokSample.WindowResetAtUtc != new DateTimeOffset(2026, 8, 18, 13, 45, 0, TimeSpan.Zero))
        {
            return false;
        }
        if (GrokUsageParser.TryParseWeeklySample(
                grokResponse.Replace("USAGE_PERIOD_TYPE_WEEKLY", "USAGE_PERIOD_TYPE_MONTHLY"),
                now,
                out _))
        {
            return false;
        }
        if (!GrokUsageParser.TryParseWeeklySample(
                grokResponse.Replace("\"creditUsagePercent\": 36.9,", ""), now, out var zeroUsage) ||
            zeroUsage.UsedPercent != 0 ||
            GrokUsageParser.TryParseWeeklySample("{\"id\":2,\"result\":{\"config\":{}}}", now, out _) ||
            GrokUsageParser.TryParseWeeklySample(grokResponse.Replace("36.9", "null"), now, out _))
            return false;
        if (GrokUsageParser.TryParseWeeklySample(
                grokResponse.Replace("2026-08-18T13:45:00Z", "2026-08-13T11:59:00Z"),
                now,
                out _))
        {
            return false;
        }

        var geminiResponse = """
            {
              "product": "antigravity",
              "quota": {
                "gemini-weekly": {
                  "remaining_fraction": 0.9142135977745056,
                  "reset_time": "2026-08-18T09:03:01Z",
                  "disabled": false
                }
              }
            }
            """;
        using var geminiStatus = JsonDocument.Parse(geminiResponse);
        if (!GeminiUsageReader.TryParseStatusLine(geminiStatus.RootElement, now, out var geminiSample) ||
            geminiSample.UsedPercent != 9 ||
            geminiSample.ObservedAtUtc != now ||
            geminiSample.WindowDurationMinutes != AiProviderUsagePolicy.WeeklyWindowMinutes ||
            geminiSample.WindowResetAtUtc != new DateTimeOffset(2026, 8, 18, 9, 3, 1, TimeSpan.Zero) ||
            GeminiUsageReader.TryParseStatusLine(geminiStatus.RootElement, now.AddDays(7), out _))
        {
            return false;
        }
        using var otherBucket = JsonDocument.Parse(geminiResponse.Replace("gemini-weekly", "gemini-5h"));
        using var disabledBucket = JsonDocument.Parse(geminiResponse.Replace("false", "true"));
        var staleGemini = AiProviderUsagePolicy.ApplyResult(AiProviderUsageSnapshot.Empty.Gemini,
            ProviderUsageReadResult.Fresh(geminiSample), now.AddMinutes(5), "unavailable");
        if (GeminiUsageReader.TryParseStatusLine(otherBucket.RootElement, now, out _) ||
            GeminiUsageReader.TryParseStatusLine(disabledBucket.RootElement, now, out _) ||
            staleGemini.RenderedText != "~9%" || staleGemini.LastUpdatedAtUtc != now)
        {
            return false;
        }

        if (!AiProviderUsagePolicy.UsesRecommendedRefreshPolicy())
        {
            return false;
        }
        if (!ClaudeUsageRetrySelfTest()) return false;
        if (!StaggeredUsageCoordinatorSelfTest()) return false;
        if (!CoordinatorLifecycleSelfTest()) return false;

        var current = new AiProviderUsageValue(
            true, 60, now.AddHours(2), string.Empty, now, 0, false);
        var claudeCurrent = new AiProviderUsageValue(
            true, 30, now.AddHours(2), string.Empty, now, 0, false);
        var unavailable = AiProviderUsageValue.Unavailable("test");
        var previous = new AiProviderUsageSnapshot(current, claudeCurrent, unavailable, unavailable);
        var retained = AiProviderUsagePolicy.ApplyResults(
            previous,
            ProviderUsageReadResult.Unavailable("offline"),
            ProviderUsageReadResult.Unavailable("unsupported"),
            ProviderUsageReadResult.Unavailable("offline"),
            ProviderUsageReadResult.Unavailable("signed out"),
            now.AddMinutes(1));
        if (!retained.Codex.Available || retained.Codex.UsedPercent != 60 ||
            retained.Codex.IsStale || retained.Codex.ConsecutiveFailures != 1 ||
            retained.Codex.RenderedText != "60%" ||
            !retained.Claude.Available || retained.Claude.UsedPercent != 30 ||
            retained.Claude.IsStale)
        {
            return false;
        }

        var staleAfterSecondFailure = AiProviderUsagePolicy.ApplyResults(
            retained,
            ProviderUsageReadResult.Unavailable("offline"),
            ProviderUsageReadResult.Unavailable("unsupported"),
            ProviderUsageReadResult.Unavailable("offline"),
            ProviderUsageReadResult.Unavailable("signed out"),
            now.AddMinutes(2));
        if (!staleAfterSecondFailure.Codex.IsStale ||
            staleAfterSecondFailure.Codex.ConsecutiveFailures != 2 ||
            staleAfterSecondFailure.Codex.RenderedText != "~60%" ||
            !staleAfterSecondFailure.Claude.IsStale)
        {
            return false;
        }

        var fresh = AiProviderUsagePolicy.ApplyResult(
            unavailable,
            ProviderUsageReadResult.Fresh(new ProviderUsageSample(
                25,
                now.AddHours(3),
                AiProviderUsagePolicy.WeeklyWindowMinutes)),
            now,
            "unavailable");
        if (!fresh.Available || fresh.UsedPercent != 25 || fresh.RenderedText != "25%" ||
            fresh.LastUpdatedAtUtc != now || fresh.ConsecutiveFailures != 0 || fresh.IsStale ||
            AiProviderUsagePolicy.ExpireIfNeeded(fresh, now.AddMinutes(5)).RenderedText != "~25%")
        {
            return false;
        }

        var reset = AiProviderUsagePolicy.ApplyResults(
            previous,
            ProviderUsageReadResult.Unavailable("offline"),
            ProviderUsageReadResult.Unavailable("unsupported"),
            ProviderUsageReadResult.Unavailable("offline"),
            ProviderUsageReadResult.Unavailable("signed out"),
            now.AddHours(2));
        if (reset.Codex.Available || reset.Claude.Available ||
            !AiProviderUsagePolicy.ExpireIfNeeded(current, now.AddHours(2)).RenderedText.Equals("\u2014", StringComparison.Ordinal) ||
            !AiProviderUsagePolicy.ExpireIfNeeded(claudeCurrent, now.AddHours(2)).RenderedText.Equals("\u2014", StringComparison.Ordinal))
            return false;

        var noReset = new AiProviderUsageValue(true, 20, null, string.Empty);
        var noResetResult = AiProviderUsagePolicy.ApplyResults(
            new AiProviderUsageSnapshot(noReset, unavailable, unavailable, unavailable),
            ProviderUsageReadResult.Unavailable("offline"),
            ProviderUsageReadResult.Unavailable("unsupported"),
            ProviderUsageReadResult.Unavailable("offline"),
            ProviderUsageReadResult.Unavailable("signed out"),
            now.AddDays(1));
        return !noResetResult.Codex.Available &&
               current.RenderedText == "60%" &&
               AiProviderUsageValue.Unavailable("test").RenderedText == "\u2014";
    }

    private static bool ClaudeUsageRetrySelfTest()
    {
        var tokenVersion = 0;
        var refreshCalls = 0;
        var fetchCalls = 0;
        var validJson = "{\"seven_day\":{\"utilization\":19.4,\"resets_at\":\"2099-01-01T00:00:00Z\"}}";
        var result = ClaudeUsageReader.ReadWithRefreshAsync(
            () => Task.FromResult<(string?, bool)>((tokenVersion == 0 ? "stale-token" : "fresh-token", false)),
            () =>
            {
                refreshCalls++;
                tokenVersion++;
                return Task.CompletedTask;
            },
            (token, _) =>
            {
                fetchCalls++;
                return Task.FromResult(token == "stale-token"
                    ? (System.Net.HttpStatusCode.Unauthorized, string.Empty)
                    : (System.Net.HttpStatusCode.OK, validJson));
            },
            CancellationToken.None).GetAwaiter().GetResult();

        var ps1 = ClaudeUsageReader.BuildRefreshStartInfo(@"C:\Apps\claude.ps1", @"C:\Cfg");
        return result.Sample is { UsedPercent: 19 } &&
               refreshCalls == 1 &&
               fetchCalls == 2 &&
               ps1.FileName == "pwsh.exe" &&
               ps1.ArgumentList.Contains(@"C:\Apps\claude.ps1");
    }

    private static bool StaggeredUsageCoordinatorSelfTest()
    {
        var state = new UsageReaderProbeState();
        using var coordinator = new AiProviderUsageCoordinator(
            new UsageReaderProbe(state, 10),
            new UsageReaderProbe(state, 20),
            new UsageReaderProbe(state, 30),
            new UsageReaderProbe(state, 40),
            TimeSpan.FromMilliseconds(25));
        coordinator.Start();
        coordinator.RequestImmediateRefresh();

        var deadline = DateTime.UtcNow.AddSeconds(2);
        AiProviderUsageSnapshot snapshot;
        do
        {
            Thread.Sleep(10);
            snapshot = coordinator.Snapshot;
        }
        while (DateTime.UtcNow < deadline &&
               (!snapshot.Codex.Available || !snapshot.Claude.Available ||
                !snapshot.Grok.Available || !snapshot.Gemini.Available));

        return state.MaxConcurrent == 1 &&
               snapshot.Codex.RenderedText == "10%" &&
               snapshot.Claude.RenderedText == "20%" &&
               snapshot.Grok.RenderedText == "30%" &&
               snapshot.Gemini.RenderedText == "40%";
    }

    private static bool CoordinatorLifecycleSelfTest()
    {
        using var entered = new ManualResetEventSlim();
        using var cancelled = new ManualResetEventSlim();
        using var finished = new ManualResetEventSlim();
        using (var coordinator = new AiProviderUsageCoordinator(
                   new LateUsageReader(entered, cancelled, finished),
                   new LateUsageReader(entered, cancelled, finished),
                   new LateUsageReader(entered, cancelled, finished),
                   new LateUsageReader(entered, cancelled, finished),
                   TimeSpan.FromHours(1)))
        {
            coordinator.Start();
            if (!entered.Wait(TimeSpan.FromSeconds(1))) return false;

            coordinator.Dispose();
            if (!cancelled.Wait(TimeSpan.FromSeconds(1)) ||
                !finished.Wait(TimeSpan.FromSeconds(2))) return false;

            // The reader deliberately returns after cancellation. Dispose must
            // prevent that late result from becoming visible.
            var lateSnapshot = coordinator.Snapshot;
            coordinator.RequestImmediateRefresh();
            coordinator.Start();
            if (lateSnapshot.Codex.Available || lateSnapshot.Claude.Available ||
                lateSnapshot.Grok.Available || lateSnapshot.Gemini.Available)
            {
                return false;
            }
        }

        var errors = 0;
        using (var racing = new AiProviderUsageCoordinator(
                   new ImmediateUnavailableReader(),
                   new ImmediateUnavailableReader(),
                   new ImmediateUnavailableReader(),
                   new ImmediateUnavailableReader(),
                   TimeSpan.FromHours(1)))
        {
            var start = Task.Run(() => TryRun(racing.Start, ref errors));
            var dispose = Task.Run(() => TryRun(racing.Dispose, ref errors));
            var request = Task.Run(() => TryRun(racing.RequestImmediateRefresh, ref errors));
            Task.WaitAll(start, dispose, request);
            racing.RequestImmediateRefresh();
            racing.Dispose();
        }

        return errors == 0;

        static void TryRun(Action action, ref int errors)
        {
            try { action(); }
            catch { Interlocked.Increment(ref errors); }
        }
    }

    private sealed class UsageReaderProbeState
    {
        public int Active;
        public int MaxConcurrent;
    }

    private sealed class UsageReaderProbe(UsageReaderProbeState state, int usedPercent)
        : IProviderUsageReader
    {
        public async Task<ProviderUsageReadResult> ReadAsync(CancellationToken cancellationToken)
        {
            var active = Interlocked.Increment(ref state.Active);
            var observed = Volatile.Read(ref state.MaxConcurrent);
            while (active > observed)
            {
                var prior = Interlocked.CompareExchange(ref state.MaxConcurrent, active, observed);
                if (prior == observed) break;
                observed = prior;
            }

            try
            {
                await Task.Delay(20, cancellationToken).ConfigureAwait(false);
                return ProviderUsageReadResult.Fresh(new ProviderUsageSample(
                    usedPercent,
                    DateTimeOffset.UtcNow.AddDays(1),
                    AiProviderUsagePolicy.WeeklyWindowMinutes));
            }
            finally
            {
                Interlocked.Decrement(ref state.Active);
            }
        }
    }

    private sealed class LateUsageReader(
        ManualResetEventSlim entered,
        ManualResetEventSlim cancelled,
        ManualResetEventSlim finished)
        : IProviderUsageReader
    {
        public async Task<ProviderUsageReadResult> ReadAsync(CancellationToken cancellationToken)
        {
            entered.Set();
            using var registration = cancellationToken.Register(cancelled.Set);
            try
            {
                await Task.Delay(250).ConfigureAwait(false);
                return ProviderUsageReadResult.Fresh(new ProviderUsageSample(
                    99,
                    DateTimeOffset.UtcNow.AddDays(1),
                    AiProviderUsagePolicy.WeeklyWindowMinutes));
            }
            finally
            {
                finished.Set();
            }
        }
    }

    private sealed class ImmediateUnavailableReader : IProviderUsageReader
    {
        public Task<ProviderUsageReadResult> ReadAsync(CancellationToken cancellationToken) =>
            Task.FromResult(ProviderUsageReadResult.Unavailable("self-test"));
    }

    private static bool TelemetryLayoutSelfTest()
    {
        if (MenuBarForm.LogicalHeight != 28 ||
            MenuBarForm.LogicalProviderIconSize != 12 ||
            MenuBarForm.MaximumInlineTrayApps != 6 ||
            MenuBarForm.TelemetryTextSlotLogicalWidth(TelemetryKind.Cpu) != 34 ||
            MenuBarForm.TelemetryTextSlotLogicalWidth(TelemetryKind.Memory) != 58 ||
            MenuBarForm.TelemetryTextSlotLogicalWidth(TelemetryKind.Network) != 84 ||
            MenuBarForm.ActionTooltip(BarAction.Bluetooth) != "Open Bluetooth controls" ||
            MenuBarForm.ScaleLogical(MenuBarForm.LogicalHeight, 1.5F) != 42 ||
            MenuBarForm.ComputeTopBarBounds(
                    new Rectangle(0, 0, 1920, 1080),
                    MenuBarForm.ScaleLogical(MenuBarForm.LogicalHeight, 1.5F)).Height != 42)
        {
            return false;
        }

        if (Math.Abs(MenuBarForm.ComputeTypographyOpticalScale(1.5F, 1.5F) - 1F) > 0.001F ||
            Math.Abs(MenuBarForm.ComputeTypographyOpticalScale(1.5F, 1F) - 1.15F) > 0.001F)
        {
            return false;
        }

        var at1280 = new[]
        {
            new[]
            {
                new TelemetrySegment(TelemetryKind.Cpu, "42%"),
                new TelemetrySegment(TelemetryKind.Memory, "11/32 GB"),
                new TelemetrySegment(TelemetryKind.Network, "↓1M ↑2M"),
                new TelemetrySegment(TelemetryKind.Codex, "70%"),
                new TelemetrySegment(TelemetryKind.Claude, "70%"),
                new TelemetrySegment(TelemetryKind.Grok, "70%"),
                new TelemetrySegment(TelemetryKind.Gemini, "70%")
            },
            new[]
            {
                new TelemetrySegment(TelemetryKind.Cpu, "42%"),
                new TelemetrySegment(TelemetryKind.Memory, "11/32 GB"),
                new TelemetrySegment(TelemetryKind.Codex, "70%"),
                new TelemetrySegment(TelemetryKind.Claude, "70%"),
                new TelemetrySegment(TelemetryKind.Grok, "70%"),
                new TelemetrySegment(TelemetryKind.Gemini, "70%")
            },
            new[]
            {
                new TelemetrySegment(TelemetryKind.Cpu, "42%"),
                new TelemetrySegment(TelemetryKind.Memory, "11G"),
                new TelemetrySegment(TelemetryKind.Codex, "70%"),
                new TelemetrySegment(TelemetryKind.Claude, "70%"),
                new TelemetrySegment(TelemetryKind.Grok, "70%"),
                new TelemetrySegment(TelemetryKind.Gemini, "70%")
            },
            new[]
            {
                new TelemetrySegment(TelemetryKind.Cpu, "42%"),
                new TelemetrySegment(TelemetryKind.Codex, "70%"),
                new TelemetrySegment(TelemetryKind.Claude, "70%"),
                new TelemetrySegment(TelemetryKind.Grok, "70%"),
                new TelemetrySegment(TelemetryKind.Gemini, "70%")
            }
        };
        var selectedAt1280 = MenuBarForm.SelectTelemetryCandidateIndex(
            new[] { 900, 700, 560, 420 },
            availableWidth: 700);
        if (selectedAt1280 != 1 ||
            at1280[selectedAt1280].Any(segment => segment.Kind == TelemetryKind.Network) ||
            at1280[selectedAt1280].Length != 6 ||
            at1280[selectedAt1280][1].Text != "11/32 GB" ||
            at1280[selectedAt1280].Count(segment => segment.Kind is
                TelemetryKind.Codex or TelemetryKind.Claude or TelemetryKind.Grok or TelemetryKind.Gemini) != 4)
        {
            return false;
        }

        const int width = 1280;
        const int groupWidth = 460;
        const int leftEnd = 150;
        const int rightStart = 1010;
        var normal = MenuBarForm.CalculateTelemetryX(width, groupWidth, leftEnd, rightStart, 8);
        var scaled = MenuBarForm.CalculateTelemetryX(
            width * 3 / 2,
            groupWidth * 3 / 2,
            leftEnd * 3 / 2,
            rightStart * 3 / 2,
            12);
        var physicalCenter = (width - groupWidth) / 2;
        return normal < physicalCenter &&
               normal >= leftEnd + 8 &&
               normal + groupWidth <= rightStart - 8 &&
               Math.Abs(scaled - normal * 3 / 2) <= 1 &&
               MenuBarForm.CalculateTelemetryX(800, 620, 120, 700, 8) == 128 &&
               AiVisibilityLayoutSelfTest();
    }

    private static bool AiVisibilityLayoutSelfTest()
    {
        var visible = BuildQaSnapshot([]) with { ActiveApp = "App" };
        var providerHits = Array.Empty<TelemetryKind>();
        using var visibleFrame = MenuBarForm.RenderOffscreen(visible, 1280, 1F,
            inspectProviderHits: hits => providerHits = hits.ToArray());
        if (!providerHits.SequenceEqual([TelemetryKind.Codex, TelemetryKind.Claude, TelemetryKind.Grok, TelemetryKind.Gemini]))
        {
            Console.Error.WriteLine("FAIL: the visible menu bar must render all four provider indicators.");
            return false;
        }

        var hidden = visible with { AiHidden = true };
        foreach (var width in new[] { 800, 1280 })
        {
            var centerRight = 0;
            using var hiddenFrame = MenuBarForm.RenderOffscreen(hidden, width, 1F,
                inspectHits: hits => centerRight = hits.Skip(1).Min(hit => hit.Left),
                inspectProviderHits: hits => providerHits = hits.ToArray());
            using var batteryFrame = MenuBarForm.RenderOffscreen(hidden with { BatteryPercent = 42 }, width, 1F);
            using var powerFrame = MenuBarForm.RenderOffscreen(hidden with { PowerMode = PowerModeKind.Saver }, width, 1F);
            var batteryVisible = DiffersFromHidden(batteryFrame);
            var powerModeVisible = DiffersFromHidden(powerFrame);
            if (providerHits.Length != 0 || !batteryVisible || !powerModeVisible)
            {
                Console.Error.WriteLine($"FAIL: hidden AI layout at {width}px. Provider hits={providerHits.Length}, battery={batteryVisible}, power mode={powerModeVisible}.");
                return false;
            }

            bool DiffersFromHidden(Bitmap frame)
            {
                // Exclude the right-side controls, whose clock can advance between draws.
                for (var y = 0; y < frame.Height; y++)
                for (var x = 0; x < centerRight; x++)
                {
                    if (frame.GetPixel(x, y) != hiddenFrame.GetPixel(x, y)) return true;
                }
                return false;
            }
        }

        return true;
    }

    private static bool OpenAiBlossomSelfTest()
    {
        var assetPath = Path.Combine(AppContext.BaseDirectory, "Assets", "OpenAI-Blossom.svg");
        using var mark = OpenAiBlossomAsset.TryLoad(assetPath);
        if (mark is null) return false;

        var bounds = mark.GetBounds();
        return mark.PointCount == 170 &&
               Math.Abs(bounds.Width - 267.198F) < 0.01F &&
               Math.Abs(bounds.Height - 264.812F) < 0.01F;
    }

    private static bool ProviderLogoSelfTest()
    {
        using var claude = MenuBarForm.TryLoadProviderMark(
            Path.Combine(AppContext.BaseDirectory, "Assets", "Claude-Mark-32.png"));
        using var grok = MenuBarForm.TryLoadProviderMark(
            Path.Combine(AppContext.BaseDirectory, "Assets", "Grok-Mark-144.png"));
        if (claude is null || grok is null ||
            claude.Size != new Size(32, 32) || grok.Size != new Size(144, 144))
        {
            return false;
        }

        using var bitmap = new Bitmap(48, 16);
        using var graphics = Graphics.FromImage(bitmap);
        graphics.Clear(Color.Transparent);
        graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        MenuBarForm.DrawProviderRasterMark(graphics, new Rectangle(2, 2, 12, 12), claude);
        MenuBarForm.DrawProviderRasterMark(graphics, new Rectangle(18, 2, 12, 12), grok);
        MenuBarForm.DrawAntigravityMark(graphics, new Rectangle(34, 2, 12, 12));

        var claudePixels = 0;
        var grokPixels = 0;
        var antigravityPixels = 0;
        var claudeHasCoral = false;
        var antigravityHasBlue = false;
        for (var y = 0; y < bitmap.Height; y++)
        {
            for (var x = 0; x < bitmap.Width; x++)
            {
                var pixel = bitmap.GetPixel(x, y);
                if (pixel.A < 24) continue;
                if (x < 16)
                {
                    claudePixels++;
                    claudeHasCoral |= pixel.R > pixel.B + 60;
                }
                else if (x < 32)
                {
                    grokPixels++;
                }
                else
                {
                    antigravityPixels++;
                    antigravityHasBlue |= pixel.B > pixel.R + 30;
                }
            }
        }

        return claudePixels >= 24 &&
               grokPixels >= 20 &&
               antigravityPixels >= 24 &&
               claudeHasCoral &&
               antigravityHasBlue;
    }
}

internal sealed class MenuBarContext : ApplicationContext
{
    private readonly bool _preview;
    private readonly bool _previewAll;
    private readonly string? _previewPower;
    private readonly SystemStateProvider _state = new();
    private readonly List<MenuBarForm> _bars = [];
    private readonly object _barsGate = new();
    private readonly int _uiThreadId = Environment.CurrentManagedThreadId;
    private readonly System.Windows.Forms.Timer _displayRebuildTimer = new()
    {
        Interval = DisplayRebuildPolicy.DebounceMilliseconds
    };
    private bool _displayRebuildPending;
    private volatile bool _disposed;

    public MenuBarContext(bool preview, bool previewAll, string? previewPower)
    {
        _preview = preview;
        _previewAll = previewAll;
        _previewPower = previewPower;
        SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;
        _displayRebuildTimer.Tick += (_, _) => RebuildAfterDisplayChange();
        RebuildBars();
        _state.Start();
    }

    private void OnDisplaySettingsChanged(object? sender, EventArgs e)
    {
        if (DisplayRebuildPolicy.Decide(_disposed, Volatile.Read(ref _displayRebuildPending)) == DisplayRebuildAction.Ignore) return;
        MenuBarForm? dispatcher;
        lock (_barsGate)
        {
            dispatcher = _bars.FirstOrDefault(form => !form.IsDisposed && form.IsHandleCreated);
        }
        // During teardown the list is intentionally empty. The active rebuild
        // enumerates current screens, so this concurrent notification is safely
        // coalesced instead of touching the UI timer from SystemEvents' thread.
        if (!DisplayRebuildPolicy.ShouldHandleDisplayChange(_disposed, dispatcher is not null)) return;
        if (dispatcher!.InvokeRequired)
        {
            try { dispatcher.BeginInvoke(new Action(ScheduleDisplayRebuild)); }
            catch (InvalidOperationException) { }
            return;
        }
        ScheduleDisplayRebuild();
    }

    private void ScheduleDisplayRebuild()
    {
        if (!DisplayRebuildPolicy.IsUiThread(_uiThreadId, Environment.CurrentManagedThreadId) || _disposed) return;
        Volatile.Write(ref _displayRebuildPending, true);
        _displayRebuildTimer.Stop();
        _displayRebuildTimer.Start();
    }

    private void RebuildAfterDisplayChange()
    {
        if (!DisplayRebuildPolicy.IsUiThread(_uiThreadId, Environment.CurrentManagedThreadId)) return;
        _displayRebuildTimer.Stop();
        if (DisplayRebuildPolicy.Decide(_disposed, Volatile.Read(ref _displayRebuildPending)) != DisplayRebuildAction.Rebuild)
        {
            return;
        }

        Volatile.Write(ref _displayRebuildPending, false);
        DisposeBarsForRebuild();
        RebuildBars();
    }

    private void DisposeBarsForRebuild()
    {
        // Explicit ABM_REMOVE happens in ReleaseAppBarForDisplayRebuild while each
        // HWND is valid; Close and Dispose then complete synchronously on this UI
        // thread before replacement bars can be shown.
        MenuBarForm[] oldBars;
        lock (_barsGate)
        {
            oldBars = _bars.ToArray();
            _bars.Clear();
        }
        foreach (var bar in oldBars)
        {
            bar.ReleaseAppBarForDisplayRebuild();
            if (!bar.IsDisposed) bar.Close();
            if (!bar.IsDisposed) bar.Dispose();
        }
    }

    private void RebuildBars()
    {
        var screens = _preview && !_previewAll
            ? Screen.AllScreens.Where(screen => screen.Primary).Take(1)
            : Screen.AllScreens.AsEnumerable();

        foreach (var screen in screens.ToArray())
        {
            MenuBarForm? bar = null;
            try
            {
                bar = new MenuBarForm(screen, _state, _preview, _previewPower);
                lock (_barsGate) _bars.Add(bar);
                bar.Show();
            }
            catch (Exception ex)
            {
                AppLog.Write($"Could not create menu bar for {screen.DeviceName}: {ex.Message}");
                if (bar is not null)
                {
                    lock (_barsGate) _bars.Remove(bar);
                    try { bar.ReleaseAppBarForDisplayRebuild(); } catch { }
                    try { bar.Close(); } catch { }
                    try { bar.Dispose(); } catch { }
                }
            }
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing && !_disposed)
        {
            _disposed = true;
            SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged;
            _displayRebuildTimer.Stop();
            _displayRebuildTimer.Dispose();
            DisposeBarsForRebuild();
            _state.Dispose();
        }
        base.Dispose(disposing);
    }
}

internal enum DisplayRebuildAction
{
    Ignore,
    Schedule,
    Rebuild
}

internal static class DisplayRebuildPolicy
{
    internal const int DebounceMilliseconds = 200;

    internal static bool ShouldHandleDisplayChange(bool disposed, bool dispatcherAvailable) =>
        !disposed && dispatcherAvailable;

    internal static bool IsUiThread(int uiThreadId, int currentThreadId) =>
        uiThreadId == currentThreadId;

    internal static DisplayRebuildAction Decide(bool disposed, bool pending) =>
        disposed ? DisplayRebuildAction.Ignore : pending ? DisplayRebuildAction.Rebuild : DisplayRebuildAction.Schedule;
}

internal static class AppLog
{
    public static void Write(string message)
    {
        var path = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "MacMakeover",
            "menu-bar.log");
        RollingLog.AppendLine(path, $"{DateTime.Now:s} {message}");
    }
}
