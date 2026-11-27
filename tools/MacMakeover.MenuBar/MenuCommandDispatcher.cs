using System.Threading.Channels;

namespace MacMakeover.MenuBar;

internal sealed class MenuCommandDispatcher : IDisposable
{
    private readonly Channel<string> _commands;
    private readonly CancellationTokenSource _stop = new();
    private readonly Task _worker;
    private int _disposed;

    internal MenuCommandDispatcher(
        Func<string, CancellationToken, Task> send,
        Action<Exception> onError,
        int capacity = 16)
    {
        _commands = Channel.CreateBounded<string>(new BoundedChannelOptions(capacity)
        {
            SingleReader = true,
            FullMode = BoundedChannelFullMode.Wait
        });
        _worker = Task.Run(async () =>
        {
            try
            {
                await foreach (var command in _commands.Reader.ReadAllAsync(_stop.Token))
                {
                    // ReadAllAsync can yield buffered entries after cancellation.
                    _stop.Token.ThrowIfCancellationRequested();
                    try
                    {
                        await send(command, _stop.Token).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException) when (_stop.IsCancellationRequested)
                    {
                        return;
                    }
                    catch (Exception exception)
                    {
                        onError(exception);
                    }
                }
            }
            catch (OperationCanceledException) when (_stop.IsCancellationRequested)
            {
            }
        });
    }

    internal bool TryEnqueue(string command) =>
        Volatile.Read(ref _disposed) == 0 && _commands.Writer.TryWrite(command);

    internal Task Completion => _worker;

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        _commands.Writer.TryComplete();
        _stop.Cancel();
        // Never wait on the UI thread for an in-flight pipe operation.
        _ = _worker.ContinueWith(_ => _stop.Dispose(), CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
    }

    internal static bool SelfTest() => RunSelfTestAsync().GetAwaiter().GetResult();

    private static async Task<bool> RunSelfTestAsync()
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var delivered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var commands = new List<string>();
        var errors = 0;
        using (var dispatcher = new MenuCommandDispatcher(async (command, token) =>
        {
            commands.Add(command);
            if (command == "apple")
            {
                started.SetResult();
                await release.Task.WaitAsync(token);
                throw new IOException("Simulated transport failure.");
            }
            if (command == "bluetooth") delivered.SetResult();
        }, _ => Interlocked.Increment(ref errors), capacity: 2))
        {
            if (!dispatcher.TryEnqueue("apple")) return false;
            await started.Task.WaitAsync(TimeSpan.FromSeconds(2));
            if (!dispatcher.TryEnqueue("network") || !dispatcher.TryEnqueue("bluetooth") ||
                dispatcher.TryEnqueue("control")) return false;
            release.SetResult();
            await delivered.Task.WaitAsync(TimeSpan.FromSeconds(2));
            dispatcher.Dispose();
            await dispatcher.Completion.WaitAsync(TimeSpan.FromSeconds(2));
            if (errors != 1 || !commands.SequenceEqual(["apple", "network", "bluetooth"]) ||
                dispatcher.TryEnqueue("desktop")) return false;
        }

        var cancellationStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;
        using var cancelled = new MenuCommandDispatcher(async (_, token) =>
        {
            Interlocked.Increment(ref calls);
            cancellationStarted.TrySetResult();
            await Task.Delay(Timeout.Infinite, token);
        }, _ => Interlocked.Increment(ref errors));
        cancelled.TryEnqueue("apple");
        await cancellationStarted.Task.WaitAsync(TimeSpan.FromSeconds(2));
        cancelled.TryEnqueue("network");
        cancelled.Dispose();
        await cancelled.Completion.WaitAsync(TimeSpan.FromSeconds(2));
        return calls == 1 && errors == 1 && !cancelled.TryEnqueue("control");
    }
}
