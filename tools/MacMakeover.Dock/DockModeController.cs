using System.Diagnostics;
using MacMakeover.Shell;

namespace MacMakeover.Dock;

internal interface IDockModeSurfaces
{
    void StopGuard();
    void PrepareDock();
    void HideNativeTaskbars();
    void ShowDockAndReserve();
    bool ReservationsReady { get; }
    string ReservationDiagnostics { get; }
    void StartGuard();
    void RemoveDock();
    void ShowNativeTaskbars();
}

/// <summary>Serializes all ownership changes on the UI thread, including display/Explorer rebuilds.</summary>
internal sealed class DockModeController(IDockModeSurfaces surfaces, TimeSpan? reservationTimeout = null,
    Action<DockModeTrace>? trace = null)
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly TimeSpan _reservationTimeout = reservationTimeout ?? TimeSpan.FromSeconds(5);
    private DockModeStatus _status = new(DockMode.NativeTaskbar, false);
    private DockMode _requestedMode = DockMode.NativeTaskbar;
    private bool _stopped;

    internal DockModeStatus Status => Volatile.Read(ref _status);
    internal bool RecoveryPending => !_stopped && _requestedMode == DockMode.Dock &&
        Status is { Mode: DockMode.NativeTaskbar, Transitioning: false, Error: not null };

    internal Task<DockModeStatus> SetModeAsync(DockMode requested, string reason = "command") =>
        ChangeAsync(requested, false, false, reason);

    private async Task<DockModeStatus> ChangeAsync(DockMode? requestedMode, bool rebuild, bool recoveryOnly, string reason)
    {
        await _gate.WaitAsync();
        var watch = Stopwatch.StartNew();
        void Record(string phase, string? detail = null) =>
            RecordTrace(new(reason, phase, watch.ElapsedMilliseconds, _requestedMode, Status, detail));
        void RunPhase(string phase, Action action)
        {
            Record(phase + "-begin");
            action();
            Record(phase + "-end");
        }
        try
        {
            if (_stopped) return new(DockMode.NativeTaskbar, false, "Dock is shutting down.");
            // Read intent after the gate: a queued retry must respect an earlier native command.
            if (recoveryOnly && !RecoveryPending) return Status;
            if (requestedMode is { } explicitMode) _requestedMode = explicitMode;
            var requested = _requestedMode;
            Record("request");
            if (Status.Mode == requested && !rebuild)
                return requested == DockMode.NativeTaskbar && Status.Error is not null
                    ? Publish(DockMode.NativeTaskbar) : Status;
            Volatile.Write(ref _status, new(Status.Mode, true));
            RunPhase("stop-guard", () => surfaces.StopGuard());
            RunPhase("remove-dock", () => surfaces.RemoveDock());
            if (requested == DockMode.NativeTaskbar)
            {
                RunPhase("show-native-taskbars", () => surfaces.ShowNativeTaskbars());
                return Publish(DockMode.NativeTaskbar);
            }

            RunPhase("prepare-dock", () => surfaces.PrepareDock());
            RunPhase("hide-native-taskbars", () => surfaces.HideNativeTaskbars());
            RunPhase("show-and-reserve", () => surfaces.ShowDockAndReserve());
            while (!surfaces.ReservationsReady)
            {
                if (_stopped) return new(DockMode.NativeTaskbar, false, "Dock is shutting down.");
                if (watch.Elapsed >= _reservationTimeout)
                {
                    try { Record("reservation-timeout", surfaces.ReservationDiagnostics); }
                    catch (Exception exception) { Record("reservation-diagnostics-failed", exception.Message); }
                    throw new TimeoutException("Dock work-area reservations were not restored within five seconds.");
                }
                await Task.Delay(50);
            }
            if (_stopped) return new(DockMode.NativeTaskbar, false, "Dock is shutting down.");
            // A slow native call can finish after the deadline with a valid reservation.
            // Keep that working Dock instead of rolling it back solely for elapsed time.
            RunPhase("start-guard", () => surfaces.StartGuard());
            return Publish(DockMode.Dock);
        }
        catch (Exception exception)
        {
            // Each cleanup is attempted even if another part fails. Native mode is the safe fallback.
            var errors = new List<string> { exception.Message };
            TryCleanup(() => RunPhase("fallback-stop-guard", () => surfaces.StopGuard()), errors);
            TryCleanup(() => RunPhase("fallback-remove-dock", () => surfaces.RemoveDock()), errors);
            TryCleanup(() => RunPhase("fallback-show-native-taskbars", () => surfaces.ShowNativeTaskbars()), errors);
            return Publish(DockMode.NativeTaskbar, string.Join(" ", errors));
        }
        finally { Record("settled"); _gate.Release(); }
    }

    internal Task<DockModeStatus> ReconcileAsync(string reason = "shell-change") => ChangeAsync(null, true, false, reason);
    internal Task<DockModeStatus> RecoverAsync() => ChangeAsync(null, false, true, "automatic-recovery");

    internal void Shutdown()
    {
        _stopped = true;
        _requestedMode = DockMode.NativeTaskbar;
        var errors = new List<string>();
        TryCleanup(surfaces.StopGuard, errors);
        TryCleanup(surfaces.RemoveDock, errors);
        TryCleanup(surfaces.ShowNativeTaskbars, errors);
        Publish(DockMode.NativeTaskbar, errors.Count == 0 ? null : string.Join(" ", errors));
        RecordTrace(new("shutdown", "settled", 0, _requestedMode, Status));
    }

    private void RecordTrace(DockModeTrace entry)
    {
        try { trace?.Invoke(entry); }
        catch (Exception exception) { Debug.WriteLine(exception); }
    }

    private static void TryCleanup(Action action, List<string> errors)
    {
        try { action(); }
        catch (Exception exception) { errors.Add(exception.Message); }
    }

    private DockModeStatus Publish(DockMode mode, string? error = null)
    {
        var status = new DockModeStatus(mode, false, error);
        Volatile.Write(ref _status, status);
        return status;
    }
}
