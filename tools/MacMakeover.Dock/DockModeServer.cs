using System.IO.Pipes;
using System.Text;
using MacMakeover.Shell;

namespace MacMakeover.Dock;

internal sealed class DockModeServer : IDisposable
{
    private readonly CancellationTokenSource _stop = new();
    private readonly Func<DockModeStatus> _status;
    private readonly Func<DockMode, Task<DockModeStatus>> _setMode;
    private readonly Task[] _listeners;
    private readonly string _pipeName;

    internal DockModeServer(Func<DockModeStatus> status, Func<DockMode, Task<DockModeStatus>> setMode, string? pipeName = null)
    {
        _status = status;
        _setMode = setMode;
        _pipeName = pipeName ?? DockModeProtocol.PipeName;
        _listeners = Enumerable.Range(0, 4).Select(_ => Task.Run(ListenAsync)).ToArray();
    }

    private async Task ListenAsync()
    {
        while (!_stop.IsCancellationRequested)
        {
            try
            {
                using var pipe = new NamedPipeServerStream(_pipeName, PipeDirection.InOut, 4,
                    PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await pipe.WaitForConnectionAsync(_stop.Token).ConfigureAwait(false);
                using var requestTimeout = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
                requestTimeout.CancelAfter(TimeSpan.FromSeconds(8));
                using var reader = new StreamReader(pipe, Encoding.UTF8, false, 1024, leaveOpen: true);
                using var writer = new StreamWriter(pipe, new UTF8Encoding(false), 1024, leaveOpen: true) { AutoFlush = true };
                var command = await DockModeProtocol.ReadLineAsync(reader, 32, requestTimeout.Token).ConfigureAwait(false);
                var result = command switch
                {
                    "status" => _status(),
                    "dock" => await _setMode(DockMode.Dock).WaitAsync(requestTimeout.Token).ConfigureAwait(false),
                    "native-taskbar" => await _setMode(DockMode.NativeTaskbar).WaitAsync(requestTimeout.Token).ConfigureAwait(false),
                    _ => _status() with { Error = "Unknown Dock mode command." }
                };
                await writer.WriteLineAsync(DockModeProtocol.Serialize(result).AsMemory(), requestTimeout.Token).ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is IOException or OperationCanceledException or UnauthorizedAccessException)
            {
                if (!_stop.IsCancellationRequested) await Task.Delay(100).ConfigureAwait(false);
            }
        }
    }

    public void Dispose()
    {
        _stop.Cancel();
        // Do not block the UI thread on a request awaiting its dispatcher.
        _ = Task.WhenAll(_listeners).ContinueWith(_ => _stop.Dispose(), TaskScheduler.Default);
    }
}
