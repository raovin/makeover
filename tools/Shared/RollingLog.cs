using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text;

namespace MacMakeover.Shell;

internal static class RollingLog
{
    internal const long DefaultMaxBytes = 512 * 1024;
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);
    private static readonly ConcurrentDictionary<string, object> FileGates = new(StringComparer.OrdinalIgnoreCase);
    private static int _processSuppressed;
    private static int _scopeSuppression;

    internal static bool IsSuppressed =>
        Volatile.Read(ref _processSuppressed) != 0 || Volatile.Read(ref _scopeSuppression) > 0;

    internal static void SuppressForProcess() => Interlocked.Exchange(ref _processSuppressed, 1);

    internal static IDisposable SuppressScope()
    {
        Interlocked.Increment(ref _scopeSuppression);
        return new Scope();
    }

    internal static void AppendLine(
        string path,
        string line,
        long maxBytes = DefaultMaxBytes,
        Action<Exception>? onFailure = null,
        bool bypassProcessSuppression = false)
    {
        if (string.IsNullOrWhiteSpace(path)) return;
        if (Volatile.Read(ref _scopeSuppression) > 0) return;
        if (!bypassProcessSuppression && Volatile.Read(ref _processSuppressed) != 0) return;

        var fullPath = Path.GetFullPath(path);
        var gate = FileGates.GetOrAdd(fullPath, static _ => new object());
        lock (gate)
        {
            if (Volatile.Read(ref _scopeSuppression) > 0) return;
            if (!bypassProcessSuppression && Volatile.Read(ref _processSuppressed) != 0) return;
            try
            {
                var directory = Path.GetDirectoryName(fullPath);
                if (!string.IsNullOrWhiteSpace(directory)) Directory.CreateDirectory(directory);
                if (maxBytes > 0 && File.Exists(fullPath) && new FileInfo(fullPath).Length >= maxBytes)
                {
                    File.Move(fullPath, fullPath + ".previous", overwrite: true);
                }
                File.AppendAllText(fullPath, line + Environment.NewLine, Utf8NoBom);
            }
            catch (Exception exception) when (IsExpectedFailure(exception))
            {
                if (onFailure is not null) onFailure(exception);
                else Debug.WriteLine("RollingLog failed: " + exception.Message);
            }
        }
    }

    internal static void PrunePidLogs(
        string directory,
        string prefix,
        string extension,
        int currentProcessId,
        int maxHistoricalFilesToKeep = 6,
        bool bypassProcessSuppression = false)
    {
        if (!bypassProcessSuppression && IsSuppressed) return;
        if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory)) return;
        try
        {
            var currentPrefix = $"{prefix}{currentProcessId}{extension}";
            var candidates = Directory.EnumerateFiles(directory, $"{prefix}*{extension}*", SearchOption.TopDirectoryOnly)
                .Where(path =>
                {
                    var fileName = Path.GetFileName(path);
                    return !fileName.StartsWith(currentPrefix, StringComparison.OrdinalIgnoreCase);
                })
                .Select(path => new FileInfo(path))
                .OrderByDescending(info => info.LastWriteTimeUtc)
                .Skip(Math.Max(0, maxHistoricalFilesToKeep))
                .ToArray();
            foreach (var stale in candidates)
            {
                try { stale.Delete(); }
                catch (Exception exception) when (IsExpectedFailure(exception)) { }
            }
        }
        catch (Exception exception) when (IsExpectedFailure(exception))
        {
            Debug.WriteLine("RollingLog prune failed: " + exception.Message);
        }
    }

    internal static bool SelfTest()
    {
        var root = Path.Combine(Path.GetTempPath(), "MacMakeover.RollingLog." + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(root);
            var logPath = Path.Combine(root, "component.log");
            using (SuppressScope())
            {
                AppendLine(logPath, "suppressed-entry", maxBytes: 32, bypassProcessSuppression: true);
            }
            if (File.Exists(logPath)) return false;

            AppendLine(logPath, new string('a', 40), maxBytes: 32, bypassProcessSuppression: true);
            AppendLine(logPath, "after-rotate", maxBytes: 32, bypassProcessSuppression: true);
            if (!File.Exists(logPath) || !File.Exists(logPath + ".previous")) return false;
            var activeText = File.ReadAllText(logPath);
            if (!activeText.Contains("after-rotate", StringComparison.Ordinal) ||
                activeText.Contains(new string('a', 40), StringComparison.Ordinal))
            {
                return false;
            }

            var currentPid = Environment.ProcessId;
            var currentFile = Path.Combine(root, $"dock-mode-{currentPid}.jsonl");
            File.WriteAllText(currentFile, "{}");
            var oldPaths = Enumerable.Range(1, 5).Select(index =>
            {
                var p = Path.Combine(root, $"dock-mode-old-{index}.jsonl");
                File.WriteAllText(p, "{}");
                File.SetLastWriteTimeUtc(p, DateTime.UtcNow.AddMinutes(-index));
                return p;
            }).ToArray();

            PrunePidLogs(root, "dock-mode-", ".jsonl", currentPid, maxHistoricalFilesToKeep: 2, bypassProcessSuppression: true);
            return File.Exists(currentFile) &&
                   File.Exists(oldPaths[0]) &&
                   File.Exists(oldPaths[1]) &&
                   !File.Exists(oldPaths[2]) &&
                   !File.Exists(oldPaths[3]) &&
                   !File.Exists(oldPaths[4]);
        }
        catch
        {
            return false;
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    private static bool IsExpectedFailure(Exception exception) =>
        exception is IOException or UnauthorizedAccessException or ArgumentException or
            NotSupportedException or System.Security.SecurityException;

    private sealed class Scope : IDisposable
    {
        private int _disposed;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0)
            {
                Interlocked.Decrement(ref _scopeSuppression);
            }
        }
    }
}
