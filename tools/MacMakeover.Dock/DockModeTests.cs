using MacMakeover.Shell;

namespace MacMakeover.Dock;

/// <summary>Runs the production ownership controller with injected surfaces; never changes the desktop.</summary>
internal static class DockModeTests
{
    internal static async Task<int> RunAsync()
    {
        try
        {
            await TestRoundTripAndDuplicateAsync();
            await TestReservationFailureAsync();
            await TestPendingRequestsAndRebuildAsync();
            await TestShutdownDuringTransitionAsync();
            await TestPreparationFailureAsync();
            await TestRebuildInNativeModeAsync();
            await TestAutomaticRecoveryAsync();
            await TestFailedLifecycleRecoveryAsync();
            await TestExplicitNativeCancelsRecoveryAsync();
            await TestQueuedRecoveryRespectsNativeAsync();
            await TestShutdownDuringRecoveryAsync();
            await TestSlowSuccessfulReservationAsync();
            await TestDiagnosticsDoNotBreakRecoveryAsync();
            TestRecoverySchedule();
            await TestRecoveryTimerAsync();
            await TestIsolatedPipeAsync();
            return 0;
        }
        catch (Exception exception)
        {
            Console.Error.WriteLine(exception);
            return 1;
        }
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private static async Task TestRoundTripAndDuplicateAsync()
    {
        var shell = new FakeSurfaces();
        var mode = new DockModeController(shell);
        var result = await mode.SetModeAsync(DockMode.Dock);
        Require(result is { Mode: DockMode.Dock, Transitioning: false, Error: null }, "Dock transition did not complete.");
        Require(shell.Events.SequenceEqual(["stop", "remove", "prepare", "hide", "show-dock", "start"]), "Dock ownership order is wrong.");
        shell.Events.Clear();
        await mode.SetModeAsync(DockMode.Dock);
        Require(shell.Events.Count == 0, "A duplicate Dock command rebuilt surfaces.");
        result = await mode.SetModeAsync(DockMode.NativeTaskbar);
        Require(result.Mode == DockMode.NativeTaskbar && !shell.Guard && !shell.Dock && shell.Native, "Native mode retained Dock ownership.");
        Require(shell.Events.SequenceEqual(["stop", "remove", "show-native"]), "Native taskbar appeared before Dock released ownership.");
        shell.Events.Clear();
        await mode.SetModeAsync(DockMode.NativeTaskbar);
        Require(shell.Events.Count == 0, "A duplicate native command changed surfaces.");
        await mode.SetModeAsync(DockMode.Dock);
        Require(shell.Dock && shell.Guard && !shell.Native, "Return from native mode failed.");
        mode.Shutdown();
        Require(shell.Native && !shell.Guard && !shell.Dock, "Shutdown did not restore native taskbars.");
    }

    private static async Task TestReservationFailureAsync()
    {
        var shell = new FakeSurfaces { Ready = false };
        var mode = new DockModeController(shell, TimeSpan.FromMilliseconds(60));
        var pending = mode.SetModeAsync(DockMode.Dock);
        Require(mode.Status.Transitioning && !shell.Guard, "Guard started before reservations were verified.");
        var result = await pending;
        Require(result is { Mode: DockMode.NativeTaskbar, Transitioning: false, Error: not null }, "Reservation failure did not report rollback.");
        Require(result.IsReachable, "An operation error incorrectly marked the resident Dock unreachable.");
        Require(!shell.Dock && !shell.Guard && shell.Native, "Reservation failure left partial Dock ownership.");
        Require(shell.Events.TakeLast(3).SequenceEqual(["stop", "remove", "show-native"]), "Rollback order is wrong.");
        shell.Ready = true;
        result = await mode.SetModeAsync(DockMode.Dock);
        Require(result.Mode == DockMode.Dock && result.Error is null, "A failed transition could not be retried.");
    }

    private static async Task TestPendingRequestsAndRebuildAsync()
    {
        var shell = new FakeSurfaces { Ready = false };
        var mode = new DockModeController(shell);
        var initial = mode.SetModeAsync(DockMode.Dock);
        var native = mode.SetModeAsync(DockMode.NativeTaskbar);
        var rebuild = mode.ReconcileAsync();
        shell.Ready = true;
        await Task.WhenAll(initial, native, rebuild);
        Require(mode.Status.Mode == DockMode.NativeTaskbar && shell.Native && !shell.Dock, "Queued display change undid the user's native-mode request.");
        Require(shell.Events.Count(e => e == "prepare") == 1, "Native reconciliation rebuilt Dock surfaces.");
    }

    private static async Task TestShutdownDuringTransitionAsync()
    {
        var shell = new FakeSurfaces { Ready = false };
        var mode = new DockModeController(shell);
        var initial = mode.SetModeAsync(DockMode.Dock);
        var queued = mode.SetModeAsync(DockMode.Dock);
        mode.Shutdown();
        await Task.WhenAll(initial, queued);
        Require(shell.Native && !shell.Dock && !shell.Guard, "Pending transition resurrected Dock after shutdown.");
        Require(!shell.Events.Contains("start"), "Guard started after shutdown.");
    }

    private static async Task TestPreparationFailureAsync()
    {
        var shell = new FakeSurfaces { FailPreparation = true };
        var mode = new DockModeController(shell);
        var result = await mode.SetModeAsync(DockMode.Dock);
        Require(result.Error is not null && shell.Native && !shell.Dock && !shell.Guard, "Partial preparation was not rolled back.");
    }

    private static async Task TestRebuildInNativeModeAsync()
    {
        var shell = new FakeSurfaces();
        var mode = new DockModeController(shell);
        // A display change or TaskbarCreated may occur without any visible Dock form.
        await mode.ReconcileAsync();
        await mode.ReconcileAsync();
        Require(!shell.Events.Contains("prepare") && !shell.Events.Contains("hide") && shell.Native,
            "Explorer/display lifecycle changed native mode.");
        await mode.SetModeAsync(DockMode.Dock);
        shell.Events.Clear();
        await mode.ReconcileAsync();
        Require(shell.Events.SequenceEqual(["stop", "remove", "prepare", "hide", "show-dock", "start"]),
            "Dock lifecycle rebuild did not reacquire reservations.");
    }

    private static async Task TestIsolatedPipeAsync()
    {
        // This listener uses a random name and fake surfaces, never the live Dock endpoint.
        var pipeName = $"MacMakeover.Dock.Mode.Test.{Guid.NewGuid():N}";
        var shell = new FakeSurfaces();
        var mode = new DockModeController(shell);
        using var server = new DockModeServer(() => mode.Status, requested => mode.SetModeAsync(requested), pipeName);
        var status = await DockModeClient.SendAsync("status", CancellationToken.None, pipeName);
        Require(status is { Mode: DockMode.NativeTaskbar, Error: null }, "Pipe status round trip failed.");
        status = await DockModeClient.SendAsync("dock", CancellationToken.None, pipeName);
        Require(status is { Mode: DockMode.Dock, Error: null } && shell.Guard, "Pipe mode request failed.");
        status = await DockModeClient.SendAsync("invalid", CancellationToken.None, pipeName);
        Require(status.Error is not null && status.Mode == DockMode.Dock, "Invalid pipe command changed mode.");
        shell.Ready = false;
        await mode.SetModeAsync(DockMode.NativeTaskbar);
        var pending = DockModeClient.SendAsync("dock", CancellationToken.None, pipeName);
        var deadline = DateTime.UtcNow.AddSeconds(2);
        while (!mode.Status.Transitioning && DateTime.UtcNow < deadline) await Task.Delay(10);
        status = await DockModeClient.SendAsync("status", CancellationToken.None, pipeName);
        Require(status.Transitioning && status.Error is null, "Status was blocked behind a mode transition.");
        shell.Ready = true;
        Require((await pending).Mode == DockMode.Dock, "Pipe transition did not settle.");
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        status = await DockModeClient.SendAsync("status", cancelled.Token, pipeName);
        Require(status.Error is not null && !status.IsReachable, "Cancelled transport reported success.");
        status = await DockModeClient.SendAsync("status", CancellationToken.None, pipeName + ".missing");
        Require(status.Error is not null && !status.IsReachable, "Missing resident Dock reported success.");
    }

    private static async Task TestAutomaticRecoveryAsync()
    {
        var shell = new FakeSurfaces { Ready = false };
        var entries = new List<DockModeTrace>();
        var mode = new DockModeController(shell, TimeSpan.FromMilliseconds(10), entries.Add);
        await mode.SetModeAsync(DockMode.Dock, "startup");
        Require(mode.RecoveryPending && shell.Native, "Startup fallback lost the requested Dock mode.");
        Require(entries.Any(entry => entry.Phase == "reservation-timeout" && entry.Detail == "test surfaces"),
            "Reservation timeout did not include surface diagnostics.");
        shell.Ready = true;
        var result = await mode.RecoverAsync();
        Require(result is { Mode: DockMode.Dock, Error: null } && !mode.RecoveryPending && shell.Guard,
            "Startup fallback needed a second explicit Dock command to recover.");
        Require(entries.Any(entry => entry.Reason == "automatic-recovery" && entry.Phase == "show-and-reserve-begin"),
            "Automatic recovery did not record its native-call phase before entering it.");
    }

    private static async Task TestFailedLifecycleRecoveryAsync()
    {
        var shell = new FakeSurfaces();
        var mode = new DockModeController(shell, TimeSpan.FromMilliseconds(10));
        await mode.SetModeAsync(DockMode.Dock);
        shell.Ready = false;
        await mode.ReconcileAsync();
        var result = await mode.ReconcileAsync();
        Require(result.Error is not null && mode.RecoveryPending && shell.Native,
            "A second shell change cleared the failed Dock request.");
        shell.Ready = true;
        result = await mode.ReconcileAsync();
        Require(result is { Mode: DockMode.Dock, Error: null } && shell.Guard,
            "Shell reconciliation kept the native fallback after reservations recovered.");
    }

    private static async Task TestExplicitNativeCancelsRecoveryAsync()
    {
        var shell = new FakeSurfaces { Ready = false };
        var mode = new DockModeController(shell, TimeSpan.FromMilliseconds(10));
        await mode.SetModeAsync(DockMode.Dock);
        var result = await mode.SetModeAsync(DockMode.NativeTaskbar);
        Require(result is { Mode: DockMode.NativeTaskbar, Error: null } && !mode.RecoveryPending,
            "Explicit native mode did not acknowledge and cancel a failed Dock request.");
        shell.Ready = true;
        shell.Events.Clear();
        await mode.RecoverAsync();
        Require(shell.Events.Count == 0 && shell.Native && !shell.Dock,
            "A scheduled retry overrode explicit native mode.");
        await mode.ReconcileAsync();
        Require(!shell.Events.Contains("prepare"), "A shell change overrode explicit native mode.");
    }

    private static async Task TestQueuedRecoveryRespectsNativeAsync()
    {
        var shell = new FakeSurfaces { Ready = false };
        var mode = new DockModeController(shell, TimeSpan.FromMilliseconds(10));
        await mode.SetModeAsync(DockMode.Dock);
        shell.Events.Clear();
        var recovering = mode.RecoverAsync();
        var native = mode.SetModeAsync(DockMode.NativeTaskbar);
        var queuedRecovery = mode.RecoverAsync();
        shell.Ready = true;
        await Task.WhenAll(recovering, native, queuedRecovery);
        Require(mode.Status.Mode == DockMode.NativeTaskbar && !mode.RecoveryPending && shell.Native && !shell.Dock,
            "A queued retry ignored the native choice ahead of it.");
        Require(shell.Events.Count(entry => entry == "prepare") == 1,
            "Recovery captured a stale Dock request before acquiring the mode gate.");
    }

    private static async Task TestShutdownDuringRecoveryAsync()
    {
        var shell = new FakeSurfaces { Ready = false };
        var mode = new DockModeController(shell, TimeSpan.FromMilliseconds(10));
        await mode.SetModeAsync(DockMode.Dock);
        var recovering = mode.RecoverAsync();
        var queued = mode.RecoverAsync();
        mode.Shutdown();
        shell.Ready = true;
        await Task.WhenAll(recovering, queued);
        Require(!mode.RecoveryPending && shell.Native && !shell.Dock && !shell.Guard && !shell.Events.Contains("start"),
            "Shutdown allowed a retry to restart the Dock guard.");
    }

    private static async Task TestSlowSuccessfulReservationAsync()
    {
        var entries = new List<DockModeTrace>();
        var shell = new FakeSurfaces
        {
            OnShowDock = () =>
            {
                Require(entries.Last().Phase == "show-and-reserve-begin",
                    "The phase start was not recorded before entering a native surface call.");
                Thread.Sleep(20);
            }
        };
        var mode = new DockModeController(shell, TimeSpan.FromMilliseconds(1), entries.Add);
        var result = await mode.SetModeAsync(DockMode.Dock);
        Require(result is { Mode: DockMode.Dock, Error: null } && shell.Guard && !shell.Native,
            "A completed native call with valid reservations was rolled back solely for elapsed time.");
    }

    private static async Task TestDiagnosticsDoNotBreakRecoveryAsync()
    {
        var shell = new FakeSurfaces();
        var mode = new DockModeController(shell, TimeSpan.FromMilliseconds(10),
            _ => throw new IOException("Simulated unavailable diagnostics"));
        Require((await mode.SetModeAsync(DockMode.Dock)).Error is null,
            "A diagnostic write failure changed a successful Dock transition.");
        shell.Ready = false;
        shell.FailDiagnostics = true;
        var result = await mode.ReconcileAsync();
        Require(result.Error?.StartsWith("Dock work-area reservations", StringComparison.Ordinal) == true && mode.RecoveryPending,
            "A diagnostic snapshot failure replaced the actual reservation failure.");
    }

    private static void TestRecoverySchedule()
    {
        var schedule = new DockModeRecoverySchedule();
        var delays = Enumerable.Range(0, 6).Select(_ => schedule.AfterAttempt(true)).ToArray();
        Require(delays.SequenceEqual(new int?[] { 2000, 4000, 8000, 16000, 32000, 60000 }),
            "Automatic recovery did not back off between failed attempts.");
        Require(schedule.AfterAttempt(true) is null && schedule.AfterAttempt(true) is null,
            "Repeated failures kept scheduling automatic attempts beyond the limit.");
        Require(schedule.AfterAttempt(false) is null && schedule.AfterAttempt(true) == 2000,
            "Success or explicit native mode did not reset the recovery schedule.");
        schedule.Reset();
        Require(schedule.AfterAttempt(true) == 2000, "A manual Dock request did not get a fresh retry schedule.");
    }

    private static Task TestRecoveryTimerAsync()
    {
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try
            {
                // An isolated hidden message loop drives the production timer with fake surfaces.
                ApplicationConfiguration.Initialize();
                using var dispatcher = new Control();
                _ = dispatcher.Handle;
                using var loop = new ApplicationContext();
                using var deadline = new System.Windows.Forms.Timer { Interval = 5000 };
                deadline.Tick += (_, _) =>
                {
                    completion.TrySetException(new TimeoutException("Isolated recovery timer test did not finish."));
                    loop.ExitThread();
                };
                dispatcher.BeginInvoke(new Action(async () =>
                {
                    try
                    {
                        var shell = new FakeSurfaces { Ready = false };
                        var mode = new DockModeController(shell, TimeSpan.FromMilliseconds(10));
                        var delays = new List<int>();
                        using var recovery = new DockModeRecoveryTimer(mode, milliseconds =>
                        {
                            delays.Add(milliseconds);
                            return 20;
                        });
                        await mode.SetModeAsync(DockMode.Dock);
                        recovery.AfterTransition();
                        while (delays.Count < 3) await Task.Delay(10);
                        Require(delays.Take(3).SequenceEqual([2000, 4000, 8000]),
                            "Real timer ticks did not increase the recovery delay.");
                        shell.Ready = true;
                        while (mode.Status.Mode != DockMode.Dock || mode.Status.Transitioning) await Task.Delay(10);
                        Require(shell.Guard && !shell.Native, "The production timer did not recover Dock automatically.");
                        var settledDelays = delays.Count;
                        await Task.Delay(80);
                        Require(delays.Count == settledDelays, "The timer kept retrying after successful recovery.");

                        shell.Ready = false;
                        await mode.ReconcileAsync();
                        recovery.AfterTransition();
                        recovery.BeforeCommand(DockMode.NativeTaskbar);
                        await mode.SetModeAsync(DockMode.NativeTaskbar);
                        recovery.AfterTransition();
                        shell.Ready = true;
                        shell.Events.Clear();
                        await Task.Delay(100);
                        Require(shell.Native && !shell.Dock && shell.Events.Count == 0,
                            "An actual timer tick undid explicit native selection.");

                        shell.Ready = false;
                        await mode.SetModeAsync(DockMode.Dock);
                        recovery.AfterTransition();
                        recovery.Dispose();
                        mode.Shutdown();
                        shell.Ready = true;
                        shell.Events.Clear();
                        await Task.Delay(80);
                        Require(shell.Native && !shell.Dock && shell.Events.Count == 0,
                            "Disposing the timer left a live recovery callback after shutdown.");
                        completion.TrySetResult();
                    }
                    catch (Exception exception) { completion.TrySetException(exception); }
                    finally { loop.ExitThread(); }
                }));
                deadline.Start();
                Application.Run(loop);
            }
            catch (Exception exception) { completion.TrySetException(exception); }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return completion.Task;
    }

    private sealed class FakeSurfaces : IDockModeSurfaces
    {
        internal List<string> Events { get; } = [];
        internal volatile bool Ready = true;
        internal bool FailPreparation;
        internal bool Guard;
        internal bool Dock;
        internal bool Native = true;
        internal Action? OnShowDock;
        internal bool FailDiagnostics;
        public bool ReservationsReady => Ready;
        public string ReservationDiagnostics => FailDiagnostics
            ? throw new IOException("Simulated unavailable monitor snapshot") : "test surfaces";
        public void StopGuard() { Events.Add("stop"); Guard = false; }
        public void PrepareDock()
        {
            Events.Add("prepare"); Dock = true;
            if (FailPreparation) throw new InvalidOperationException("Simulated construction failure.");
        }
        public void HideNativeTaskbars() { Events.Add("hide"); Native = false; }
        public void ShowDockAndReserve() { Events.Add("show-dock"); OnShowDock?.Invoke(); }
        public void StartGuard() { Events.Add("start"); Guard = true; }
        public void RemoveDock() { Events.Add("remove"); Dock = false; }
        public void ShowNativeTaskbars() { Events.Add("show-native"); Native = true; }
    }
}
