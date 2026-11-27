namespace MacMakeover.MenuHost;

// WMI writes can take seconds. Keep one setter in flight and retain only the
// newest pending value so an older PowerShell process cannot undo a newer drag.
internal sealed class BrightnessWriteQueue(Action<int> write, Action<Exception> onError)
{
    private readonly object _gate = new();
    private int? _pending;
    private Task? _worker;

    internal Task Enqueue(int percent)
    {
        lock (_gate)
        {
            _pending = Math.Clamp(percent, 0, 100);
            return _worker ??= Task.Run(Drain);
        }
    }

    private void Drain()
    {
        while (true)
        {
            int percent;
            lock (_gate)
            {
                if (_pending is not { } next)
                {
                    _worker = null;
                    return;
                }
                percent = next;
                _pending = null;
            }

            try
            {
                write(percent);
            }
            catch (Exception exception)
            {
                onError(exception);
            }
        }
    }

    internal static bool SelfTest()
    {
        using var firstStarted = new ManualResetEventSlim();
        using var releaseFirst = new ManualResetEventSlim();
        var writes = new List<int>();
        var failures = 0;
        var queue = new BrightnessWriteQueue(
            value =>
            {
                lock (writes) writes.Add(value);
                if (value != 10) return;
                firstStarted.Set();
                if (!releaseFirst.Wait(5000)) throw new TimeoutException();
                throw new IOException("Simulated WMI failure.");
            },
            _ => Interlocked.Increment(ref failures));

        var first = queue.Enqueue(10);
        try
        {
            if (!firstStarted.Wait(2000)) return false;
            var intermediate = queue.Enqueue(30);
            var latest = queue.Enqueue(80);
            if (!ReferenceEquals(first, intermediate) || !ReferenceEquals(first, latest)) return false;
            releaseFirst.Set();
            if (!latest.Wait(2000)) return false;
            lock (writes)
            {
                if (!writes.SequenceEqual([10, 80]) || failures != 1) return false;
            }

            // The queue must accept a new batch after draining and clamp values.
            if (!queue.Enqueue(150).Wait(2000)) return false;
            lock (writes) return writes.SequenceEqual([10, 80, 100]);
        }
        finally
        {
            releaseFirst.Set();
            first.Wait(6000);
        }
    }
}
