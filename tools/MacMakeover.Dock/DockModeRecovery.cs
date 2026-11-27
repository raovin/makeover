using MacMakeover.Shell;

namespace MacMakeover.Dock;

/// <summary>Owns one UI timer, armed only while a failed Dock request needs recovery.</summary>
internal sealed class DockModeRecoveryTimer : IDisposable
{
    private readonly System.Windows.Forms.Timer _timer = new();
    private readonly DockModeRecoverySchedule _schedule = new();
    private readonly DockModeController _mode;
    private readonly Func<int, int> _delay;
    private bool _recovering;
    private bool _disposed;

    internal DockModeRecoveryTimer(DockModeController mode, Func<int, int>? delay = null)
    {
        _mode = mode;
        _delay = delay ?? (milliseconds => milliseconds);
        _timer.Tick += async (_, _) =>
        {
            _timer.Stop();
            if (_disposed || _recovering) return;
            _recovering = true;
            try { await _mode.RecoverAsync(); }
            finally
            {
                _recovering = false;
                AfterTransition();
            }
        };
    }

    internal void BeforeCommand(DockMode mode)
    {
        if (_disposed) return;
        _timer.Stop();
        if (mode == DockMode.Dock) _schedule.Reset();
    }

    internal void AfterTransition()
    {
        if (_disposed) return;
        _timer.Stop();
        if (_recovering || _mode.Status.Transitioning) return;
        var delay = _schedule.AfterAttempt(_mode.RecoveryPending);
        if (delay is not { } milliseconds) return;
        _timer.Interval = _delay(milliseconds);
        _timer.Start();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _timer.Stop();
        _timer.Dispose();
    }
}

/// <summary>Retries only failed Dock requests; stops after six automatic attempts.</summary>
internal sealed class DockModeRecoverySchedule
{
    private int _failures;

    internal void Reset() => _failures = 0;

    internal int? AfterAttempt(bool recoveryPending)
    {
        if (!recoveryPending) { Reset(); return null; }
        _failures = Math.Min(_failures + 1, 7);
        return _failures > 6 ? null : Math.Min(60000, 2000 << (_failures - 1));
    }
}
