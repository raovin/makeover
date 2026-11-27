using System.Diagnostics;
using System.IO.Pipes;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace MacMakeover.Shell;

internal enum DockMode { Dock, NativeTaskbar }

internal sealed record DockModeStatus(DockMode Mode, bool Transitioning, string? Error = null, bool IsReachable = true);

internal static class DockModeProtocol
{
    internal static string PipeName
    {
        get
        {
            using var identity = WindowsIdentity.GetCurrent();
            using var process = Process.GetCurrentProcess();
            return $"MacMakeover.Dock.Mode.{identity.User?.Value ?? throw new InvalidOperationException("Missing user SID")}.{process.SessionId}";
        }
    }

    internal static readonly JsonSerializerOptions JsonOptions = new()
    {
        Converters = { new JsonStringEnumConverter() }
    };

    internal static string Serialize(DockModeStatus status) => JsonSerializer.Serialize(status, JsonOptions);

    // Fixed small commands and responses; do not let a connected client allocate an unbounded line.
    internal static async Task<string> ReadLineAsync(StreamReader reader, int limit, CancellationToken cancellationToken)
    {
        var value = new StringBuilder();
        var buffer = new char[1];
        while (await reader.ReadAsync(buffer.AsMemory(), cancellationToken).ConfigureAwait(false) != 0)
        {
            if (buffer[0] == '\n') return value.ToString().TrimEnd('\r');
            if (value.Length >= limit) throw new IOException("Dock mode message is too long.");
            value.Append(buffer[0]);
        }
        throw new IOException("Dock mode connection closed before a complete response.");
    }
}

internal static class DockModeClient
{
    internal static Task<DockModeStatus> GetStatusAsync(CancellationToken cancellationToken = default) =>
        SendAsync("status", cancellationToken);

    internal static Task<DockModeStatus> SetModeAsync(DockMode mode, CancellationToken cancellationToken = default) =>
        SendAsync(mode == DockMode.NativeTaskbar ? "native-taskbar" : "dock", cancellationToken);

    internal static async Task<DockModeStatus> SendAsync(string command, CancellationToken cancellationToken, string? pipeName = null)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(8));
        try
        {
            using var pipe = new NamedPipeClientStream(".", pipeName ?? DockModeProtocol.PipeName,
                PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            await pipe.ConnectAsync(1000, timeout.Token).ConfigureAwait(false);
            using var reader = new StreamReader(pipe, Encoding.UTF8, false, 1024, leaveOpen: true);
            using var writer = new StreamWriter(pipe, new UTF8Encoding(false), 1024, leaveOpen: true) { AutoFlush = true };
            await writer.WriteLineAsync(command.AsMemory(), timeout.Token).ConfigureAwait(false);
            var response = await DockModeProtocol.ReadLineAsync(reader, 4096, timeout.Token).ConfigureAwait(false);
            var status = JsonSerializer.Deserialize<DockModeStatus>(response, DockModeProtocol.JsonOptions);
            if (status is null || !Enum.IsDefined(status.Mode)) throw new IOException("Invalid Dock mode response.");
            return status;
        }
        catch (Exception exception) when (exception is IOException or TimeoutException or OperationCanceledException or UnauthorizedAccessException or JsonException)
        {
            return new(DockMode.Dock, false, $"Dock mode request failed: {exception.Message}", IsReachable: false);
        }
    }
}
