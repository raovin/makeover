using System.Diagnostics;

namespace MacMakeover.Dock;

/// <summary>Shell artwork is loaded only on two background STA threads, never during painting or input.</summary>
internal sealed class DockIconLoader : IDisposable
{
    private static readonly Lazy<DockIconLoader> Instance = new(() => new DockIconLoader());
    internal static DockIconLoader Shared => Instance.Value;
    internal static void DisposeShared()
    {
        if (Instance.IsValueCreated) Instance.Value.Dispose();
    }
    private readonly object _gate = new();
    private readonly Queue<Work> _queue = new();
    private readonly Dictionary<string, Work> _pending = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Entry> _cache = new(StringComparer.OrdinalIgnoreCase);
    private readonly int _queueLimit;
    private readonly int _cacheLimit;
    private readonly Thread[] _workers;
    private readonly Func<Func<Image?>, Image?> _load;
    private long _sequence;
    private bool _disposed;

    internal DockIconLoader(int queueLimit = 64, int cacheLimit = 96, Func<Func<Image?>, Image?>? load = null)
    {
        _load = load ?? (factory => factory());
        _queueLimit = Math.Max(1, queueLimit);
        _cacheLimit = Math.Max(1, cacheLimit);
        _workers = Enumerable.Range(0, 2).Select(index =>
        {
            var worker = new Thread(Run) { IsBackground = true, Name = $"Dock artwork {index + 1}" };
            worker.SetApartmentState(ApartmentState.STA);
            worker.Start();
            return worker;
        }).ToArray();
    }

    // The recipient owns the detached image, including when its UI has already disappeared.
    internal IDisposable? Request(string key, Func<Image?> load, Action<Image?> completed)
    {
        lock (_gate)
        {
            if (_disposed) return null;
            if (_cache.TryGetValue(key, out var entry))
            {
                entry.LastUse = ++_sequence;
                if (entry.Image is not null)
                {
                    var image = new Bitmap(entry.Image);
                    var subscription = new Subscription(completed);
                    ThreadPool.QueueUserWorkItem(_ => subscription.Deliver(image));
                    return subscription;
                }
                if (DateTime.UtcNow < entry.RetryAfter) return null;
                _cache.Remove(key);
            }
            if (_pending.TryGetValue(key, out var pending))
            {
                var subscription = new Subscription(completed);
                pending.Recipients.Add(subscription);
                return subscription;
            }
            if (_queue.Count >= _queueLimit) return null;
            var recipient = new Subscription(completed);
            var work = new Work(key, load, [recipient]);
            _pending.Add(key, work);
            _queue.Enqueue(work);
            Monitor.Pulse(_gate);
            return recipient;
        }
    }

    private void Run()
    {
        while (true)
        {
            Work work;
            lock (_gate)
            {
                while (!_disposed && _queue.Count == 0) Monitor.Wait(_gate);
                if (_disposed) return;
                work = _queue.Dequeue();
            }

            Image? loaded = null;
            try { loaded = _load(work.Load); }
            catch (Exception exception) { Debug.WriteLine($"Dock artwork: {exception.Message}"); }

            List<(Subscription Recipient, Image? Image)> deliveries = [];
            lock (_gate)
            {
                _pending.Remove(work.Key);
                if (_disposed)
                {
                    loaded?.Dispose();
                    return;
                }
                while (_cache.Count >= _cacheLimit)
                {
                    var oldest = _cache.MinBy(pair => pair.Value.LastUse);
                    _cache.Remove(oldest.Key);
                    oldest.Value.Image?.Dispose();
                }
                _cache[work.Key] = new Entry(loaded, ++_sequence, DateTime.UtcNow.AddSeconds(30));
                foreach (var recipient in work.Recipients)
                {
                    if (recipient.IsCancelled) continue;
                    deliveries.Add((recipient, loaded is null ? null : new Bitmap(loaded)));
                }
            }
            foreach (var delivery in deliveries) delivery.Recipient.Deliver(delivery.Image);
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            foreach (var work in _pending.Values)
                foreach (var recipient in work.Recipients) recipient.Dispose();
            _pending.Clear();
            _queue.Clear();
            foreach (var entry in _cache.Values) entry.Image?.Dispose();
            _cache.Clear();
            Monitor.PulseAll(_gate);
        }
        // Shell extensions cannot be forcibly cancelled. Workers are background threads;
        // shutdown never joins them and their eventual results are disposed above.
    }

    private sealed record Work(string Key, Func<Image?> Load, List<Subscription> Recipients);
    private sealed class Entry(Image? image, long lastUse, DateTime retryAfter)
    {
        internal Image? Image { get; } = image;
        internal long LastUse { get; set; } = lastUse;
        internal DateTime RetryAfter { get; } = retryAfter;
    }

    private sealed class Subscription(Action<Image?> completed) : IDisposable
    {
        private Action<Image?>? _completed = completed;
        internal bool IsCancelled => Volatile.Read(ref _completed) is null;
        internal void Deliver(Image? image)
        {
            var callback = Interlocked.Exchange(ref _completed, null);
            if (callback is null) { image?.Dispose(); return; }
            try { callback(image); }
            catch (Exception exception)
            {
                image?.Dispose();
                Debug.WriteLine($"Dock artwork delivery: {exception.Message}");
            }
        }
        public void Dispose() => Interlocked.Exchange(ref _completed, null);
    }
}
