using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using Microsoft.Win32;

namespace MacMakeover.MenuBar;

internal sealed record AiProviderUsageValue(
    bool Available,
    int UsedPercent,
    DateTimeOffset? WindowResetAtUtc,
    string UnavailableReason,
    DateTimeOffset? LastUpdatedAtUtc = null,
    int ConsecutiveFailures = 0,
    bool IsStale = false)
{
    public static AiProviderUsageValue Unavailable(string reason) =>
        new(false, 0, null, reason);

    public string RenderedText => Available
        ? $"{(IsStale ? "~" : string.Empty)}{UsedPercent.ToString(CultureInfo.InvariantCulture)}%"
        : "\u2014";

    public string RenderedToken => Available
        ? $"{(IsStale ? "~" : string.Empty)}{UsedPercent.ToString(CultureInfo.InvariantCulture)}"
        : "\u2014";

    internal bool CanRetainAt(DateTimeOffset nowUtc) =>
        Available && WindowResetAtUtc is { } resetAt && resetAt > nowUtc;

    internal bool HasExpiredAt(DateTimeOffset nowUtc) =>
        Available && WindowResetAtUtc is { } resetAt && resetAt <= nowUtc;
}

internal sealed record AiProviderUsageSnapshot(
    AiProviderUsageValue Codex,
    AiProviderUsageValue Claude,
    AiProviderUsageValue Grok,
    AiProviderUsageValue Gemini)
{
    public static AiProviderUsageSnapshot Empty { get; } = new(
        AiProviderUsageValue.Unavailable("No fresh Codex allowance data"),
        AiProviderUsageValue.Unavailable("Awaiting Claude allowance data"),
        AiProviderUsageValue.Unavailable("No fresh Grok allowance data"),
        AiProviderUsageValue.Unavailable(GeminiUsageReader.UnavailableReason));
}

internal readonly record struct ProviderUsageSample(
    int UsedPercent,
    DateTimeOffset? WindowResetAtUtc,
    long WindowDurationMinutes,
    DateTimeOffset? ObservedAtUtc = null);

internal sealed record ProviderUsageReadResult(
    bool HasSample,
    ProviderUsageSample Sample,
    string Reason)
{
    public static ProviderUsageReadResult Fresh(ProviderUsageSample sample) =>
        new(true, sample, string.Empty);

    public static ProviderUsageReadResult Unavailable(string reason) =>
        new(false, default, reason);
}

internal interface IProviderUsageReader
{
    int ReadTimeoutSeconds => AiProviderUsagePolicy.RefreshTimeoutSeconds;
    Task<ProviderUsageReadResult> ReadAsync(CancellationToken cancellationToken);
}

internal static class ProviderExecutableLocator
{
    internal static string? Find(string fileName)
    {
        var directories = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        AddPath(directories, Environment.GetEnvironmentVariable("PATH"));
        AddPath(directories, ReadRegistryPath(Registry.CurrentUser, @"Environment"));
        AddPath(
            directories,
            ReadRegistryPath(
                Registry.LocalMachine,
                @"SYSTEM\CurrentControlSet\Control\Session Manager\Environment"));

        var npmPrefix = Environment.GetEnvironmentVariable("NPM_CONFIG_PREFIX");
        if (!string.IsNullOrWhiteSpace(npmPrefix)) directories.Add(npmPrefix);
        directories.Add(Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "npm"));
        var userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        directories.Add(Path.Combine(userProfile, ".local", "bin"));
        directories.Add(Path.Combine(userProfile, ".grok", "bin"));
        directories.Add(Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "agy",
            "bin"));

        foreach (var directory in directories)
        {
            try
            {
                var candidate = Path.Combine(directory, fileName);
                if (File.Exists(candidate)) return candidate;
            }
            catch
            {
                // Ignore malformed or inaccessible PATH entries.
            }
        }

        return null;
    }

    private static void AddPath(HashSet<string> directories, string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return;
        foreach (var directory in path.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            var clean = Environment.ExpandEnvironmentVariables(directory.Trim().Trim('"'));
            if (clean.Length > 0) directories.Add(clean);
        }
    }

    private static string? ReadRegistryPath(RegistryKey hive, string subkey)
    {
        try
        {
            using var key = hive.OpenSubKey(subkey, writable: false);
            return key?.GetValue("Path", null, RegistryValueOptions.DoNotExpandEnvironmentNames)
                as string;
        }
        catch
        {
            return null;
        }
    }
}

internal static class AiProviderUsagePolicy
{
    internal const long WeeklyWindowMinutes = 7L * 24L * 60L;
    internal const int RefreshIntervalMinutes = 2;
    internal const int ProviderCount = 4;
    internal const int ProviderSpacingSeconds = RefreshIntervalMinutes * 60 / ProviderCount;
    internal const int RefreshTimeoutSeconds = 12;
    internal const int StaleAfterMinutes = 5;
    internal const int StaleAfterFailures = 2;

    internal static int ClampUsedPercent(int percent) => Math.Clamp(percent, 0, 100);

    internal static bool IsWeeklyWindow(long? durationMinutes) =>
        durationMinutes == WeeklyWindowMinutes;

    internal static bool UsesRecommendedRefreshPolicy() =>
        RefreshIntervalMinutes == 2 &&
        ProviderSpacingSeconds == 30 &&
        StaleAfterMinutes == 5 &&
        StaleAfterFailures == 2;

    internal static AiProviderUsageSnapshot ApplyResults(
        AiProviderUsageSnapshot previous,
        ProviderUsageReadResult codex,
        ProviderUsageReadResult claude,
        ProviderUsageReadResult grok,
        ProviderUsageReadResult gemini,
        DateTimeOffset nowUtc)
    {
        return new(
            ApplyResult(previous.Codex, codex, nowUtc, "Codex allowance data unavailable"),
            ApplyResult(previous.Claude, claude, nowUtc, "Claude allowance data unavailable"),
            ApplyResult(previous.Grok, grok, nowUtc, "Grok allowance data unavailable"),
            ApplyResult(previous.Gemini, gemini, nowUtc, "Gemini allowance data unavailable"));
    }

    internal static AiProviderUsageValue ExpireIfNeeded(
        AiProviderUsageValue value,
        DateTimeOffset nowUtc)
    {
        if (value.HasExpiredAt(nowUtc))
            return AiProviderUsageValue.Unavailable("Allowance window expired; awaiting fresh data");
        if (!value.Available) return value;

        var staleByAge = value.LastUpdatedAtUtc is not { } updatedAt ||
                         nowUtc - updatedAt >= TimeSpan.FromMinutes(StaleAfterMinutes);
        var isStale = value.IsStale ||
                      value.ConsecutiveFailures >= StaleAfterFailures ||
                      staleByAge;
        return isStale == value.IsStale ? value : value with { IsStale = isStale };
    }

    internal static AiProviderUsageValue ApplyResult(
        AiProviderUsageValue previous,
        ProviderUsageReadResult result,
        DateTimeOffset nowUtc,
        string fallbackReason)
    {
        if (result.HasSample &&
            IsWeeklyWindow(result.Sample.WindowDurationMinutes) &&
            result.Sample.WindowResetAtUtc is { } resetAt &&
            resetAt > nowUtc)
        {
            var sample = result.Sample;
            return ExpireIfNeeded(new(
                true,
                ClampUsedPercent(sample.UsedPercent),
                resetAt,
                string.Empty,
                sample.ObservedAtUtc ?? nowUtc,
                0,
                false), nowUtc);
        }

        var reason = string.IsNullOrWhiteSpace(result.Reason) ? fallbackReason : result.Reason;
        if (!previous.CanRetainAt(nowUtc))
            return AiProviderUsageValue.Unavailable(reason);

        var failures = previous.ConsecutiveFailures + 1;
        var staleByAge = previous.LastUpdatedAtUtc is not { } updatedAt ||
                         nowUtc - updatedAt >= TimeSpan.FromMinutes(StaleAfterMinutes);
        return previous with
        {
            UnavailableReason = reason,
            ConsecutiveFailures = failures,
            IsStale = previous.IsStale || failures >= StaleAfterFailures || staleByAge
        };
    }
}

internal static class CodexUsageParser
{
    internal static bool TryParseWeeklySample(
        string json,
        DateTimeOffset nowUtc,
        out ProviderUsageSample sample)
    {
        sample = default;
        try
        {
            using var document = JsonDocument.Parse(json);
            return TryParseWeeklySample(document.RootElement, nowUtc, out sample);
        }
        catch (JsonException)
        {
            return false;
        }
    }

    internal static bool TryParseWeeklySample(
        JsonElement response,
        DateTimeOffset nowUtc,
        out ProviderUsageSample sample)
    {
        sample = default;
        if (!response.TryGetProperty("result", out var result) ||
            result.ValueKind != JsonValueKind.Object ||
            !result.TryGetProperty("rateLimits", out var rateLimits) ||
            rateLimits.ValueKind != JsonValueKind.Object)
        {
            return false;
        }

        if (result.TryGetProperty("rateLimitsByLimitId", out var byLimitId) &&
            byLimitId.ValueKind == JsonValueKind.Object &&
            byLimitId.TryGetProperty("codex", out var codexRateLimits) &&
            codexRateLimits.ValueKind == JsonValueKind.Object &&
            TryParseWeeklyWindow(codexRateLimits, nowUtc, out sample))
        {
            return true;
        }

        return TryParseWeeklyWindow(rateLimits, nowUtc, out sample);
    }

    internal static bool TryGetUsedPercent(JsonElement window, out int usedPercent)
    {
        if (TryGetInt32(window, "usedPercent", out usedPercent))
        {
            usedPercent = AiProviderUsagePolicy.ClampUsedPercent(usedPercent);
            return true;
        }

        if (TryGetInt32(window, "remainingPercent", out var remainingPercent))
        {
            usedPercent = AiProviderUsagePolicy.ClampUsedPercent(100 - remainingPercent);
            return true;
        }

        usedPercent = 0;
        return false;
    }

    private static bool TryParseWeeklyWindow(
        JsonElement rateLimits,
        DateTimeOffset nowUtc,
        out ProviderUsageSample sample)
    {
        sample = default;
        foreach (var name in new[] { "primary", "secondary" })
        {
            if (!rateLimits.TryGetProperty(name, out var window) ||
                window.ValueKind != JsonValueKind.Object ||
                !TryGetInt64(window, "windowDurationMins", out var durationMinutes) ||
                !AiProviderUsagePolicy.IsWeeklyWindow(durationMinutes) ||
                !TryGetUsedPercent(window, out var usedPercent))
            {
                continue;
            }

            if (!window.TryGetProperty("resetsAt", out var resetAt) ||
                resetAt.ValueKind != JsonValueKind.Number ||
                !resetAt.TryGetInt64(out var resetUnixSeconds))
            {
                continue;
            }

            DateTimeOffset resetAtUtc;
            try
            {
                resetAtUtc = DateTimeOffset.FromUnixTimeSeconds(resetUnixSeconds);
            }
            catch (ArgumentOutOfRangeException)
            {
                continue;
            }

            if (resetAtUtc <= nowUtc) continue;
            sample = new(usedPercent, resetAtUtc, durationMinutes);
            return true;
        }

        return false;
    }

    private static bool TryGetInt32(JsonElement parent, string propertyName, out int value)
    {
        if (parent.TryGetProperty(propertyName, out var property) &&
            property.ValueKind == JsonValueKind.Number &&
            property.TryGetInt32(out value))
        {
            return true;
        }

        value = 0;
        return false;
    }

    private static bool TryGetInt64(JsonElement parent, string propertyName, out long value)
    {
        if (parent.TryGetProperty(propertyName, out var property) &&
            property.ValueKind == JsonValueKind.Number &&
            property.TryGetInt64(out value))
        {
            return true;
        }

        value = 0;
        return false;
    }
}

internal sealed class CodexUsageReader : IProviderUsageReader
{
    private const string RateLimitsRequest =
        "{\"id\":2,\"method\":\"account/rateLimits/read\",\"params\":null}";
    private const string InitializedNotification = "{\"method\":\"initialized\"}";
    private const string InitializeRequest =
        "{\"id\":1,\"method\":\"initialize\",\"params\":{\"clientInfo\":{\"name\":\"MacMakeoverMenuBar\",\"version\":\"1.0\"}}}";

    public async Task<ProviderUsageReadResult> ReadAsync(CancellationToken cancellationToken)
    {
        var executable = ProviderExecutableLocator.Find("codex.cmd") ??
                         ProviderExecutableLocator.Find("codex.ps1") ??
                         ProviderExecutableLocator.Find("codex.exe");
        if (executable is null)
        {
            return ProviderUsageReadResult.Unavailable(
                "Codex CLI not found; install Codex and sign in with its supported account flow");
        }

        using var process = new Process { StartInfo = BuildStartInfo(executable) };
        try
        {
            if (!process.Start())
            {
                return ProviderUsageReadResult.Unavailable("Codex app-server could not start");
            }
        }
        catch
        {
            return ProviderUsageReadResult.Unavailable("Codex app-server could not start");
        }

        // Drain stderr without retaining or logging it. Provider errors can contain
        // headers or other credential-adjacent material.
        _ = process.StandardError.BaseStream.CopyToAsync(Stream.Null);
        try
        {
            await SendAsync(process, InitializeRequest, cancellationToken).ConfigureAwait(false);
            var initializeResponse = await process.StandardOutput
                .ReadLineAsync(cancellationToken)
                .ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(initializeResponse) || IsError(initializeResponse))
            {
                return ProviderUsageReadResult.Unavailable("Codex app-server initialization failed");
            }

            await SendAsync(process, InitializedNotification, cancellationToken).ConfigureAwait(false);
            await SendAsync(process, RateLimitsRequest, cancellationToken).ConfigureAwait(false);

            while (true)
            {
                var line = await process.StandardOutput.ReadLineAsync(cancellationToken)
                    .ConfigureAwait(false);
                if (line is null) break;
                if (TryReadRateLimits(line, DateTimeOffset.UtcNow, out var sample))
                {
                    return ProviderUsageReadResult.Fresh(sample);
                }

                if (IsCompletedRateLimitResponse(line))
                {
                    return ProviderUsageReadResult.Unavailable(
                        "Codex app-server did not return allowance data");
                }
            }

            return ProviderUsageReadResult.Unavailable(
                "Codex app-server closed before returning allowance data");
        }
        catch (OperationCanceledException)
        {
            return ProviderUsageReadResult.Unavailable("Codex allowance request timed out");
        }
        catch
        {
            return ProviderUsageReadResult.Unavailable("Codex allowance request failed");
        }
        finally
        {
            try { process.StandardInput.Close(); } catch { }
            try
            {
                if (!process.HasExited) process.Kill(entireProcessTree: true);
            }
            catch { }
            try { process.WaitForExit(1000); } catch { }
        }
    }

    internal static bool TryReadRateLimits(
        string json,
        DateTimeOffset nowUtc,
        out ProviderUsageSample sample)
    {
        sample = default;
        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            if (!root.TryGetProperty("id", out var id) ||
                id.ValueKind != JsonValueKind.Number ||
                !id.TryGetInt32(out var requestId) ||
                requestId != 2)
            {
                return false;
            }

            return CodexUsageParser.TryParseWeeklySample(root, nowUtc, out sample);
        }
        catch (JsonException)
        {
            return false;
        }
    }

    internal static ProcessStartInfo BuildStartInfo(string executablePath)
    {
        var extension = Path.GetExtension(executablePath);
        var startInfo = new ProcessStartInfo
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            WorkingDirectory = Path.GetTempPath()
        };

        if (extension.Equals(".cmd", StringComparison.OrdinalIgnoreCase) ||
            extension.Equals(".bat", StringComparison.OrdinalIgnoreCase))
        {
            startInfo.FileName = Environment.GetEnvironmentVariable("ComSpec") ?? "cmd.exe";
            startInfo.Arguments = $"/d /s /c \"\"{executablePath}\" app-server --stdio\"";
        }
        else if (extension.Equals(".ps1", StringComparison.OrdinalIgnoreCase))
        {
            startInfo.FileName = "pwsh.exe";
            startInfo.ArgumentList.Add("-NoLogo");
            startInfo.ArgumentList.Add("-NoProfile");
            startInfo.ArgumentList.Add("-NonInteractive");
            startInfo.ArgumentList.Add("-ExecutionPolicy");
            startInfo.ArgumentList.Add("Bypass");
            startInfo.ArgumentList.Add("-File");
            startInfo.ArgumentList.Add(executablePath);
            startInfo.ArgumentList.Add("app-server");
            startInfo.ArgumentList.Add("--stdio");
        }
        else
        {
            startInfo.FileName = executablePath;
            startInfo.ArgumentList.Add("app-server");
            startInfo.ArgumentList.Add("--stdio");
        }

        return startInfo;
    }

    private static async Task SendAsync(
        Process process,
        string message,
        CancellationToken cancellationToken)
    {
        await process.StandardInput.WriteLineAsync(message).ConfigureAwait(false);
        await process.StandardInput.FlushAsync(cancellationToken).ConfigureAwait(false);
    }

    private static bool IsError(string json)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            return document.RootElement.TryGetProperty("error", out _);
        }
        catch (JsonException)
        {
            return true;
        }
    }

    internal static bool IsCompletedRateLimitResponse(string json)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            return root.ValueKind == JsonValueKind.Object &&
                   root.TryGetProperty("id", out var id) &&
                   id.ValueKind == JsonValueKind.Number &&
                   id.TryGetInt32(out var requestId) &&
                   requestId == 2 &&
                   (root.TryGetProperty("error", out _) || root.TryGetProperty("result", out _));
        }
        catch (JsonException)
        {
            return false;
        }
    }
}

internal static class GrokUsageParser
{
    private const string WeeklyPeriodType = "USAGE_PERIOD_TYPE_WEEKLY";

    internal static bool TryParseWeeklySample(
        string json,
        DateTimeOffset nowUtc,
        out ProviderUsageSample sample)
    {
        sample = default;
        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            if (!IsResponse(root, 2) ||
                !root.TryGetProperty("result", out var result) ||
                result.ValueKind != JsonValueKind.Object ||
                !result.TryGetProperty("config", out var config) ||
                config.ValueKind != JsonValueKind.Object ||
                !config.TryGetProperty("currentPeriod", out var period) ||
                period.ValueKind != JsonValueKind.Object ||
                !period.TryGetProperty("type", out var periodType) ||
                periodType.ValueKind != JsonValueKind.String ||
                !string.Equals(periodType.GetString(), WeeklyPeriodType, StringComparison.Ordinal) ||
                !period.TryGetProperty("end", out var end) ||
                end.ValueKind != JsonValueKind.String ||
                !DateTimeOffset.TryParse(
                    end.GetString(),
                    CultureInfo.InvariantCulture,
                    DateTimeStyles.AllowWhiteSpaces | DateTimeStyles.AssumeUniversal,
                    out var resetAtUtc) ||
                resetAtUtc <= nowUtc)
            {
                return false;
            }

            // Grok's protobuf JSON omits numeric scalars at their default (zero).
            // Require the live weekly period above before accepting that default.
            var usagePercent = 0D;
            if (config.TryGetProperty("creditUsagePercent", out var usage) &&
                (usage.ValueKind != JsonValueKind.Number ||
                 !usage.TryGetDouble(out usagePercent) ||
                 double.IsNaN(usagePercent) || double.IsInfinity(usagePercent)))
                return false;

            sample = new(
                AiProviderUsagePolicy.ClampUsedPercent((int)Math.Floor(usagePercent)),
                resetAtUtc.ToUniversalTime(),
                AiProviderUsagePolicy.WeeklyWindowMinutes);
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    internal static bool IsResponse(JsonElement root, int expectedId) =>
        root.TryGetProperty("id", out var id) &&
        id.ValueKind == JsonValueKind.Number &&
        id.TryGetInt32(out var requestId) &&
        requestId == expectedId;
}

internal sealed class GrokUsageReader : IProviderUsageReader
{
    private const string InitializeRequest =
        "{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"initialize\",\"params\":{\"protocolVersion\":1,\"clientCapabilities\":{\"fs\":{\"readTextFile\":false,\"writeTextFile\":false},\"terminal\":false},\"_meta\":{\"startupHints\":{\"nonInteractive\":true,\"skipGitStatus\":true,\"skipProjectLayout\":true},\"clientType\":\"mac-makeover-menu-bar\",\"clientVersion\":\"1.0\"}}}";
    private const string BillingRequest =
        "{\"jsonrpc\":\"2.0\",\"id\":2,\"method\":\"_x.ai/billing\",\"params\":{}}";

    public async Task<ProviderUsageReadResult> ReadAsync(CancellationToken cancellationToken)
    {
        var executable = ProviderExecutableLocator.Find("grok.cmd") ??
                         ProviderExecutableLocator.Find("grok.ps1") ??
                         ProviderExecutableLocator.Find("grok.exe");
        if (executable is null)
        {
            return ProviderUsageReadResult.Unavailable(
                "Grok CLI not found; install Grok Build and sign in");
        }

        using var process = new Process { StartInfo = BuildStartInfo(executable) };
        try
        {
            if (!process.Start())
            {
                return ProviderUsageReadResult.Unavailable("Grok agent could not start");
            }
        }
        catch
        {
            return ProviderUsageReadResult.Unavailable("Grok agent could not start");
        }

        // The agent owns its authenticated session. Drain diagnostics without
        // retaining or logging credential-adjacent output.
        _ = process.StandardError.BaseStream.CopyToAsync(Stream.Null);
        try
        {
            await SendAsync(process, InitializeRequest, cancellationToken).ConfigureAwait(false);
            if (!await WaitForSuccessfulResponseAsync(process, 1, cancellationToken).ConfigureAwait(false))
            {
                return ProviderUsageReadResult.Unavailable("Grok agent initialization failed");
            }

            await SendAsync(process, BillingRequest, cancellationToken).ConfigureAwait(false);
            while (true)
            {
                var line = await process.StandardOutput.ReadLineAsync(cancellationToken)
                    .ConfigureAwait(false);
                if (line is null) break;
                if (GrokUsageParser.TryParseWeeklySample(line, DateTimeOffset.UtcNow, out var sample))
                {
                    return ProviderUsageReadResult.Fresh(sample);
                }

                if (IsErrorResponse(line, 2))
                {
                    return ProviderUsageReadResult.Unavailable(
                        "Grok agent did not return weekly allowance data");
                }
                if (IsSuccessfulBillingResponse(line))
                    return ProviderUsageReadResult.Unavailable("Grok returned no fresh weekly allowance");
            }

            return ProviderUsageReadResult.Unavailable(
                "Grok agent closed before returning allowance data");
        }
        catch (OperationCanceledException)
        {
            return ProviderUsageReadResult.Unavailable("Grok allowance request timed out");
        }
        catch
        {
            return ProviderUsageReadResult.Unavailable("Grok allowance request failed");
        }
        finally
        {
            try { process.StandardInput.Close(); } catch { }
            try
            {
                if (!process.HasExited) process.Kill(entireProcessTree: true);
            }
            catch { }
            try { process.WaitForExit(1000); } catch { }
        }
    }

    internal static ProcessStartInfo BuildStartInfo(string executablePath)
    {
        var extension = Path.GetExtension(executablePath);
        var startInfo = new ProcessStartInfo
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            WorkingDirectory = Path.GetTempPath()
        };

        if (extension.Equals(".cmd", StringComparison.OrdinalIgnoreCase) ||
            extension.Equals(".bat", StringComparison.OrdinalIgnoreCase))
        {
            startInfo.FileName = Environment.GetEnvironmentVariable("ComSpec") ?? "cmd.exe";
            startInfo.Arguments = $"/d /s /c \"\"{executablePath}\" agent stdio\"";
        }
        else if (extension.Equals(".ps1", StringComparison.OrdinalIgnoreCase))
        {
            startInfo.FileName = "pwsh.exe";
            startInfo.ArgumentList.Add("-NoLogo");
            startInfo.ArgumentList.Add("-NoProfile");
            startInfo.ArgumentList.Add("-NonInteractive");
            startInfo.ArgumentList.Add("-ExecutionPolicy");
            startInfo.ArgumentList.Add("Bypass");
            startInfo.ArgumentList.Add("-File");
            startInfo.ArgumentList.Add(executablePath);
            startInfo.ArgumentList.Add("agent");
            startInfo.ArgumentList.Add("stdio");
        }
        else
        {
            startInfo.FileName = executablePath;
            startInfo.ArgumentList.Add("agent");
            startInfo.ArgumentList.Add("stdio");
        }

        return startInfo;
    }

    private static async Task<bool> WaitForSuccessfulResponseAsync(
        Process process,
        int expectedId,
        CancellationToken cancellationToken)
    {
        while (true)
        {
            var line = await process.StandardOutput.ReadLineAsync(cancellationToken)
                .ConfigureAwait(false);
            if (line is null) return false;
            try
            {
                using var document = JsonDocument.Parse(line);
                var root = document.RootElement;
                if (!GrokUsageParser.IsResponse(root, expectedId)) continue;
                return !root.TryGetProperty("error", out _);
            }
            catch (JsonException)
            {
                // Ignore non-protocol startup output and continue to the response.
            }
        }
    }

    private static bool IsErrorResponse(string json, int expectedId)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            return GrokUsageParser.IsResponse(root, expectedId) &&
                   root.TryGetProperty("error", out _);
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static bool IsSuccessfulBillingResponse(string json)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            return GrokUsageParser.IsResponse(document.RootElement, 2) &&
                   document.RootElement.TryGetProperty("result", out _);
        }
        catch (JsonException) { return false; }
    }

    private static async Task SendAsync(
        Process process,
        string message,
        CancellationToken cancellationToken)
    {
        await process.StandardInput.WriteLineAsync(message).ConfigureAwait(false);
        await process.StandardInput.FlushAsync(cancellationToken).ConfigureAwait(false);
    }

}

internal sealed class ClaudeUsageReader : IProviderUsageReader
{
    private const string ExpiredLoginReason = "Claude Code login expired; run claude auth login";
    private static readonly HttpClient UsageClient = new();

    public async Task<ProviderUsageReadResult> ReadAsync(CancellationToken cancellationToken)
    {
        // /usage is interactive and the installed CLI rejects --ax-screen-reader.
        // Query the same OAuth usage endpoint used by Claude Code, without a turn.
        try
        {
            var configDirectory = Environment.GetEnvironmentVariable("CLAUDE_CONFIG_DIR");
            if (string.IsNullOrWhiteSpace(configDirectory))
                configDirectory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".claude");
            configDirectory = Path.GetFullPath(configDirectory);
            var credentialsPath = Path.Combine(configDirectory, ".credentials.json");
            if (!File.Exists(credentialsPath))
                return ProviderUsageReadResult.Unavailable("Sign in to Claude Code to show usage");

            return await ReadWithRefreshAsync(
                () => ReadCredentialsAsync(credentialsPath, cancellationToken),
                () => RefreshLoginAsync(configDirectory, cancellationToken),
                (token, ct) => FetchUsageAsync(token, ct),
                cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return ProviderUsageReadResult.Unavailable("Claude allowance request timed out");
        }
        catch
        {
            return ProviderUsageReadResult.Unavailable("Claude allowance request failed");
        }
    }

    private static async Task<(string? AccessToken, bool Expired)> ReadCredentialsAsync(
        string path, CancellationToken cancellationToken)
    {
        using var credentials = JsonDocument.Parse(
            await File.ReadAllTextAsync(path, cancellationToken).ConfigureAwait(false));
        if (!credentials.RootElement.TryGetProperty("claudeAiOauth", out var oauth) ||
            oauth.ValueKind != JsonValueKind.Object)
            return (null, false);

        var token = oauth.TryGetProperty("accessToken", out var accessToken) &&
                    accessToken.ValueKind == JsonValueKind.String ? accessToken.GetString() : null;
        var expired = oauth.TryGetProperty("expiresAt", out var expiry) &&
                      expiry.ValueKind == JsonValueKind.Number && expiry.TryGetInt64(out var milliseconds) &&
                      milliseconds <= DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        return (token, expired);
    }

    internal static async Task<ProviderUsageReadResult> ReadWithRefreshAsync(
        Func<Task<(string? AccessToken, bool Expired)>> readCredentials,
        Func<Task> refreshLogin,
        Func<string, CancellationToken, Task<(System.Net.HttpStatusCode StatusCode, string Json)>> fetchUsage,
        CancellationToken cancellationToken)
    {
        var refreshed = false;
        var (accessToken, expired) = await readCredentials().ConfigureAwait(false);
        if (expired)
        {
            // Claude Code owns refresh and writes the updated credentials itself.
            refreshed = true;
            await refreshLogin().ConfigureAwait(false);
            (accessToken, expired) = await readCredentials().ConfigureAwait(false);
            if (expired)
                return ProviderUsageReadResult.Unavailable(ExpiredLoginReason);
        }
        if (string.IsNullOrWhiteSpace(accessToken))
            return ProviderUsageReadResult.Unavailable("Sign in to Claude Code to show usage");

        var (statusCode, json) = await fetchUsage(accessToken, cancellationToken).ConfigureAwait(false);
        if ((statusCode is System.Net.HttpStatusCode.Unauthorized or System.Net.HttpStatusCode.Forbidden) && !refreshed)
        {
            await refreshLogin().ConfigureAwait(false);
            (accessToken, expired) = await readCredentials().ConfigureAwait(false);
            if (expired || string.IsNullOrWhiteSpace(accessToken))
                return ProviderUsageReadResult.Unavailable(ExpiredLoginReason);
            (statusCode, json) = await fetchUsage(accessToken, cancellationToken).ConfigureAwait(false);
        }

        if (statusCode is System.Net.HttpStatusCode.Unauthorized or System.Net.HttpStatusCode.Forbidden)
            return ProviderUsageReadResult.Unavailable(ExpiredLoginReason);
        if ((int)statusCode < 200 || (int)statusCode >= 300)
            return ProviderUsageReadResult.Unavailable("Claude usage service is unavailable");
        return ClaudeUsageParser.TryParseWeeklyJson(json, DateTimeOffset.UtcNow, out var sample)
            ? ProviderUsageReadResult.Fresh(sample)
            : ProviderUsageReadResult.Unavailable("Claude returned no fresh weekly allowance");
    }

    private static async Task<(System.Net.HttpStatusCode StatusCode, string Json)> FetchUsageAsync(
        string accessToken, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "https://api.anthropic.com/api/oauth/usage");
        request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", accessToken);
        request.Headers.Add("anthropic-beta", "oauth-2025-04-20");
        using var response = await UsageClient.SendAsync(request, cancellationToken).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode) return (response.StatusCode, string.Empty);
        var json = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        return (response.StatusCode, json);
    }

    internal static ProcessStartInfo BuildRefreshStartInfo(string executable, string configDirectory)
    {
        var extension = Path.GetExtension(executable);
        var startInfo = new ProcessStartInfo
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            WorkingDirectory = Path.GetTempPath()
        };
        startInfo.Environment["CLAUDE_CONFIG_DIR"] = configDirectory;
        if (extension.Equals(".cmd", StringComparison.OrdinalIgnoreCase) ||
            extension.Equals(".bat", StringComparison.OrdinalIgnoreCase))
        {
            startInfo.FileName = Environment.GetEnvironmentVariable("ComSpec") ?? "cmd.exe";
            startInfo.Arguments = $"/d /s /c \"\"{executable}\" auth status --json\"";
        }
        else if (extension.Equals(".ps1", StringComparison.OrdinalIgnoreCase))
        {
            startInfo.FileName = "pwsh.exe";
            startInfo.ArgumentList.Add("-NoLogo");
            startInfo.ArgumentList.Add("-NoProfile");
            startInfo.ArgumentList.Add("-NonInteractive");
            startInfo.ArgumentList.Add("-ExecutionPolicy");
            startInfo.ArgumentList.Add("Bypass");
            startInfo.ArgumentList.Add("-File");
            startInfo.ArgumentList.Add(executable);
            startInfo.ArgumentList.Add("auth");
            startInfo.ArgumentList.Add("status");
            startInfo.ArgumentList.Add("--json");
        }
        else
        {
            startInfo.FileName = executable;
            startInfo.ArgumentList.Add("auth");
            startInfo.ArgumentList.Add("status");
            startInfo.ArgumentList.Add("--json");
        }
        return startInfo;
    }

    private static async Task RefreshLoginAsync(string configDirectory, CancellationToken cancellationToken)
    {
        var executable = ProviderExecutableLocator.Find("claude.exe")
            ?? ProviderExecutableLocator.Find("claude.cmd")
            ?? ProviderExecutableLocator.Find("claude.ps1");
        if (executable is null) return;
        var startInfo = BuildRefreshStartInfo(executable, configDirectory);

        using var process = Process.Start(startInfo);
        if (process is null) return;
        try
        {
            process.StandardInput.Close();
            await Task.WhenAll(
                process.StandardOutput.BaseStream.CopyToAsync(Stream.Null, cancellationToken),
                process.StandardError.BaseStream.CopyToAsync(Stream.Null, cancellationToken),
                process.WaitForExitAsync(cancellationToken)).ConfigureAwait(false);
        }
        finally
        {
            try
            {
                if (!process.HasExited) process.Kill(entireProcessTree: true);
            }
            catch (InvalidOperationException) { }
        }
    }
}

internal static class ClaudeUsageParser
{
    private const string WeeklyPrefix = "Current week (all models):";

    internal static bool TryParseWeeklyJson(string json, DateTimeOffset nowUtc, out ProviderUsageSample sample)
    {
        sample = default;
        try
        {
            using var document = JsonDocument.Parse(json);
            if (!document.RootElement.TryGetProperty("seven_day", out var weekly) ||
                weekly.ValueKind != JsonValueKind.Object ||
                !weekly.TryGetProperty("utilization", out var utilization) ||
                !utilization.TryGetDouble(out var used) || !double.IsFinite(used) || used is < 0 or > 100 ||
                !weekly.TryGetProperty("resets_at", out var reset) || reset.ValueKind != JsonValueKind.String ||
                !DateTimeOffset.TryParse(reset.GetString(), CultureInfo.InvariantCulture,
                    DateTimeStyles.AssumeUniversal, out var resetAt) || resetAt <= nowUtc)
                return false;
            sample = new((int)Math.Floor(used), resetAt.ToUniversalTime(), AiProviderUsagePolicy.WeeklyWindowMinutes);
            return true;
        }
        catch (JsonException) { return false; }
        catch (InvalidOperationException) { return false; }
    }

    internal static bool TryParseWeeklySample(
        string output,
        DateTimeOffset nowUtc,
        out ProviderUsageSample sample)
    {
        sample = default;
        if (string.IsNullOrWhiteSpace(output)) return false;

        foreach (var line in output.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            if (!line.TrimStart().StartsWith(WeeklyPrefix, StringComparison.Ordinal)) continue;
            if (TryParseWeeklyLine(line, nowUtc, out sample)) return true;
        }

        return false;
    }

    internal static bool TryParseWeeklyLine(
        string line,
        DateTimeOffset nowUtc,
        out ProviderUsageSample sample)
    {
        sample = default;
        // The separator between "used" and "resets" is a decorative middle dot in the
        // CLI output. Match it glyph-agnostically (".*?") so the weekly percentage and
        // reset timestamp — both ASCII — parse even if that byte sequence is ever
        // mis-decoded; the anchored prefix and required "resets" keep this precise.
        var match = System.Text.RegularExpressions.Regex.Match(
            line,
            @"^\s*Current week \(all models\):\s*(?<used>\d{1,3})%\s+used\b.*?\bresets\s+(?<reset>.+?)\s*$",
            System.Text.RegularExpressions.RegexOptions.CultureInvariant);
        if (!match.Success ||
            !int.TryParse(match.Groups["used"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var usedPercent) ||
            usedPercent is < 0 or > 100 ||
            !TryParseReset(match.Groups["reset"].Value, nowUtc, out var resetAtUtc))
        {
            return false;
        }

        sample = new(
            usedPercent,
            resetAtUtc,
            AiProviderUsagePolicy.WeeklyWindowMinutes);
        return true;
    }

    private static bool TryParseReset(
        string resetText,
        DateTimeOffset nowUtc,
        out DateTimeOffset resetAtUtc)
    {
        resetAtUtc = default;
        var match = System.Text.RegularExpressions.Regex.Match(
            resetText,
            @"^(?<monthDay>[A-Za-z]{3,9}\s+\d{1,2})(?:,\s*(?<year>\d{4}))?,\s*(?<time>\d{1,2}(?::\d{2})?\s*[AaPp][Mm])(?:\s+\((?<zone>[^)]+)\))?$",
            System.Text.RegularExpressions.RegexOptions.CultureInvariant);
        if (!match.Success ||
            !DateTime.TryParseExact(
                match.Groups["monthDay"].Value,
                ["MMM d", "MMMM d"],
                CultureInfo.InvariantCulture,
                DateTimeStyles.AllowWhiteSpaces,
                out var monthDay) ||
            !DateTime.TryParseExact(
                match.Groups["time"].Value.Replace(" ", string.Empty, StringComparison.Ordinal),
                ["h:mmtt", "htt"],
                CultureInfo.InvariantCulture,
                DateTimeStyles.AllowWhiteSpaces,
                out var clockTime))
        {
            return false;
        }

        var zoneName = match.Groups["zone"].Success
            ? match.Groups["zone"].Value.Trim()
            : string.Empty;
        if (!TryResolveTimeZone(zoneName, out var timeZone)) return false;

        var localNow = TimeZoneInfo.ConvertTime(nowUtc, timeZone).DateTime;
        var latestSupportedReset = nowUtc.AddMinutes(AiProviderUsagePolicy.WeeklyWindowMinutes);
        var hasExplicitYear = match.Groups["year"].Success;
        var year = hasExplicitYear &&
                   int.TryParse(match.Groups["year"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var parsedYear)
            ? parsedYear
            : localNow.Year;

        for (var attempt = 0; attempt < (hasExplicitYear ? 1 : 2); attempt++)
        {
            DateTime localReset;
            try
            {
                localReset = new DateTime(
                    year,
                    monthDay.Month,
                    monthDay.Day,
                    clockTime.Hour,
                    clockTime.Minute,
                    0,
                    DateTimeKind.Unspecified);
            }
            catch (ArgumentOutOfRangeException)
            {
                return false;
            }

            if (!timeZone.IsInvalidTime(localReset))
            {
                var offsets = timeZone.IsAmbiguousTime(localReset)
                    ? timeZone.GetAmbiguousTimeOffsets(localReset)
                    : [timeZone.GetUtcOffset(localReset)];
                foreach (var offset in offsets)
                {
                    var candidate = new DateTimeOffset(localReset, offset).ToUniversalTime();
                    if (candidate > nowUtc && candidate <= latestSupportedReset)
                    {
                        resetAtUtc = candidate;
                        return true;
                    }
                }
            }

            if (hasExplicitYear) break;
            year++;
        }

        return false;
    }

    private static bool TryResolveTimeZone(string zoneName, out TimeZoneInfo timeZone)
    {
        if (string.IsNullOrWhiteSpace(zoneName))
        {
            timeZone = TimeZoneInfo.Local;
            return true;
        }

        if (zoneName.Equals("UTC", StringComparison.OrdinalIgnoreCase) ||
            zoneName.Equals("Etc/UTC", StringComparison.OrdinalIgnoreCase) ||
            zoneName.Equals("GMT", StringComparison.OrdinalIgnoreCase))
        {
            timeZone = TimeZoneInfo.Utc;
            return true;
        }

        try
        {
            timeZone = TimeZoneInfo.FindSystemTimeZoneById(zoneName);
            return true;
        }
        catch (TimeZoneNotFoundException)
        {
            // Windows uses a different identifier for the IANA London zone.
            if (zoneName.Equals("Europe/London", StringComparison.OrdinalIgnoreCase))
            {
                try
                {
                    timeZone = TimeZoneInfo.FindSystemTimeZoneById("GMT Standard Time");
                    return true;
                }
                catch (TimeZoneNotFoundException) { }
                catch (InvalidTimeZoneException) { }
            }
        }
        catch (InvalidTimeZoneException)
        {
        }

        timeZone = TimeZoneInfo.Utc;
        return false;
    }
}

internal sealed class GeminiUsageReader : IProviderUsageReader
{
    internal const string UnavailableReason =
        "Open Antigravity CLI and run /usage to update the top bar";

    private static string CachePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "MacMakeover", "config", "agy-usage.json");

    // Antigravity's status line sends quota data while the user is running the CLI.
    // The bar only reads the saved sample, even when the CLI needs authentication.
    public async Task<ProviderUsageReadResult> ReadAsync(CancellationToken cancellationToken)
    {
        try
        {
            await using var file = new FileStream(CachePath, FileMode.Open, FileAccess.Read,
                FileShare.Read | FileShare.Delete, 4096, FileOptions.Asynchronous);
            var sample = await JsonSerializer.DeserializeAsync<ProviderUsageSample>(file,
                cancellationToken: cancellationToken).ConfigureAwait(false);
            return IsCurrentSample(sample, DateTimeOffset.UtcNow)
                ? ProviderUsageReadResult.Fresh(sample)
                : ProviderUsageReadResult.Unavailable(UnavailableReason);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or OperationCanceledException)
        {
            return ProviderUsageReadResult.Unavailable(UnavailableReason);
        }
    }

    internal static void RecordStatusLine(Stream input)
    {
        try
        {
            using var payload = JsonDocument.Parse(input);
            if (!TryParseStatusLine(payload.RootElement, DateTimeOffset.UtcNow, out var sample))
                return;

            var path = CachePath;
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var staged = path + "." + Guid.NewGuid().ToString("N");
            try
            {
                File.WriteAllText(staged, JsonSerializer.Serialize(sample));
                File.Move(staged, path, overwrite: true);
            }
            finally
            {
                File.Delete(staged);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { }
    }

    internal static bool TryParseStatusLine(JsonElement root, DateTimeOffset nowUtc, out ProviderUsageSample sample)
    {
        sample = default;
        if (root.ValueKind != JsonValueKind.Object ||
            !root.TryGetProperty("product", out var product) || product.ValueKind != JsonValueKind.String ||
            !product.ValueEquals("antigravity") ||
            !root.TryGetProperty("quota", out var quota) || quota.ValueKind != JsonValueKind.Object ||
            !quota.TryGetProperty("gemini-weekly", out var weekly) || weekly.ValueKind != JsonValueKind.Object ||
            (weekly.TryGetProperty("disabled", out var disabled) && disabled.ValueKind != JsonValueKind.False) ||
            !weekly.TryGetProperty("remaining_fraction", out var remaining) ||
            remaining.ValueKind != JsonValueKind.Number || !remaining.TryGetDouble(out var fraction) ||
            !double.IsFinite(fraction) || fraction is < 0 or > 1 ||
            !weekly.TryGetProperty("reset_time", out var reset) || reset.ValueKind != JsonValueKind.String ||
            !DateTimeOffset.TryParse(reset.GetString(), CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal, out var resetAt) || resetAt <= nowUtc)
        {
            return false;
        }

        sample = new(100 - (int)Math.Floor(fraction * 100D), resetAt.ToUniversalTime(),
            AiProviderUsagePolicy.WeeklyWindowMinutes, nowUtc);
        return true;
    }

    private static bool IsCurrentSample(ProviderUsageSample sample, DateTimeOffset nowUtc) =>
        sample.UsedPercent is >= 0 and <= 100 &&
        AiProviderUsagePolicy.IsWeeklyWindow(sample.WindowDurationMinutes) &&
        sample.WindowResetAtUtc > nowUtc &&
        sample.ObservedAtUtc is { } observedAt && observedAt <= nowUtc;
}

internal sealed class AiProviderUsageCoordinator : IDisposable
{
    private readonly object _gate = new();
    private readonly System.Threading.Timer _timer;
    private readonly IProviderUsageReader[] _readers;
    private readonly TimeSpan _providerSpacing;
    private readonly SemaphoreSlim _refreshGate = new(1, 1);
    // Canceled in Dispose. Disposed only after that cancel returns and every
    // registered worker has exited, so in-flight reads can still take Token.
    private readonly CancellationTokenSource _lifetime = new();
    private AiProviderUsageSnapshot _snapshot = AiProviderUsageSnapshot.Empty;
    private int _nextProviderIndex;
    private int _refreshAllRequested;
    private int _requestWorkerRunning;
    private int _registeredOperations;
    private bool _started;
    private bool _cancelCompleted;
    private bool _lifetimeReleased;
    private volatile bool _disposed;

    public AiProviderUsageCoordinator(
        IProviderUsageReader? codexReader = null,
        IProviderUsageReader? claudeReader = null,
        IProviderUsageReader? grokReader = null,
        IProviderUsageReader? geminiReader = null,
        TimeSpan? providerSpacing = null)
    {
        _readers =
        [
            codexReader ?? new CodexUsageReader(),
            claudeReader ?? new ClaudeUsageReader(),
            grokReader ?? new GrokUsageReader(),
            geminiReader ?? new GeminiUsageReader()
        ];
        _providerSpacing = providerSpacing ??
                           TimeSpan.FromSeconds(AiProviderUsagePolicy.ProviderSpacingSeconds);
        _timer = new System.Threading.Timer(
            _ => _ = ObserveCancellation(RefreshNextProviderAsync()),
            null,
            Timeout.Infinite,
            Timeout.Infinite);
    }

    public AiProviderUsageSnapshot Snapshot
    {
        get
        {
            lock (_gate)
            {
                var nowUtc = DateTimeOffset.UtcNow;
                var expired = _snapshot with
                {
                    Codex = AiProviderUsagePolicy.ExpireIfNeeded(_snapshot.Codex, nowUtc),
                    Claude = AiProviderUsagePolicy.ExpireIfNeeded(_snapshot.Claude, nowUtc),
                    Grok = AiProviderUsagePolicy.ExpireIfNeeded(_snapshot.Grok, nowUtc),
                    Gemini = AiProviderUsagePolicy.ExpireIfNeeded(_snapshot.Gemini, nowUtc)
                };
                _snapshot = expired;
                return expired;
            }
        }
    }

    public void Start()
    {
        var refreshNow = false;
        lock (_gate)
        {
            if (_started || _disposed) return;
            _started = true;
            // Same lock as Dispose's state change, so Change cannot follow Dispose.
            _timer.Change(_providerSpacing, _providerSpacing);
            refreshNow = true;
        }

        if (refreshNow) RequestImmediateRefresh();
    }

    internal void RequestImmediateRefresh()
    {
        if (_disposed) return;
        Interlocked.Exchange(ref _refreshAllRequested, 1);
        if (Interlocked.CompareExchange(ref _requestWorkerRunning, 1, 0) == 0)
            _ = ObserveCancellation(Task.Run(ProcessRequestedRefreshesAsync));
    }

    private async Task ProcessRequestedRefreshesAsync()
    {
        if (!TryRegisterOperation())
        {
            Volatile.Write(ref _requestWorkerRunning, 0);
            return;
        }

        try
        {
            do
            {
                Interlocked.Exchange(ref _refreshAllRequested, 0);
                await _refreshGate.WaitAsync(_lifetime.Token).ConfigureAwait(false);
                try
                {
                    for (var index = 0; index < _readers.Length && !_disposed; index++)
                        await RefreshProviderAsync(index).ConfigureAwait(false);
                    if (!_disposed) _nextProviderIndex = 0;
                }
                finally
                {
                    _refreshGate.Release();
                }
            }
            while (!_disposed && Volatile.Read(ref _refreshAllRequested) != 0);
        }
        catch (OperationCanceledException)
        {
            // Shutdown cancels the wait. Caught so the discarded task does not fault.
        }
        finally
        {
            Volatile.Write(ref _requestWorkerRunning, 0);
            if (!_disposed && Volatile.Read(ref _refreshAllRequested) != 0)
                RequestImmediateRefresh();
            CompleteOperation();
        }
    }

    private async Task RefreshNextProviderAsync()
    {
        if (!TryRegisterOperation()) return;
        var gateHeld = false;
        try
        {
            if (_disposed || !await _refreshGate.WaitAsync(0).ConfigureAwait(false)) return;
            gateHeld = true;
            var index = _nextProviderIndex;
            _nextProviderIndex = (_nextProviderIndex + 1) % _readers.Length;
            await RefreshProviderAsync(index).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // Discarded timer work must not fault when shutdown cancels the read.
        }
        finally
        {
            if (gateHeld) _refreshGate.Release();
            CompleteOperation();
        }
    }

    private async Task RefreshProviderAsync(int index)
    {
        // Caller holds a registered operation, so _lifetime is still alive here.
        if (_disposed) return;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        timeout.CancelAfter(TimeSpan.FromSeconds(_readers[index].ReadTimeoutSeconds));
        var result = await ReadSafelyAsync(_readers[index], timeout.Token).ConfigureAwait(false);
        var nowUtc = DateTimeOffset.UtcNow;
        lock (_gate)
        {
            if (_disposed) return;
            _snapshot = index switch
            {
                0 => _snapshot with
                {
                    Codex = AiProviderUsagePolicy.ApplyResult(
                        _snapshot.Codex, result, nowUtc, "Codex allowance data unavailable")
                },
                1 => _snapshot with
                {
                    Claude = AiProviderUsagePolicy.ApplyResult(
                        _snapshot.Claude, result, nowUtc, "Claude allowance data unavailable")
                },
                2 => _snapshot with
                {
                    Grok = AiProviderUsagePolicy.ApplyResult(
                        _snapshot.Grok, result, nowUtc, "Grok allowance data unavailable")
                },
                3 => _snapshot with
                {
                    Gemini = AiProviderUsagePolicy.ApplyResult(
                        _snapshot.Gemini, result, nowUtc, "Gemini allowance data unavailable")
                },
                _ => _snapshot
            };
        }
    }

    private static async Task<ProviderUsageReadResult> ReadSafelyAsync(
        IProviderUsageReader reader,
        CancellationToken cancellationToken)
    {
        try
        {
            return await reader.ReadAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return ProviderUsageReadResult.Unavailable("Provider allowance request timed out");
        }
        catch
        {
            return ProviderUsageReadResult.Unavailable("Provider allowance request failed");
        }
    }

    public void Dispose()
    {
        var cancelOnCaller = false;
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            // No registered worker means Cancel has no reader callback to run.
            cancelOnCaller = _registeredOperations == 0;
        }

        // Change runs under _gate and only before _disposed is set, so this
        // cannot overlap Start. Do not hold _gate: a callback may need it.
        _timer.Dispose();
        if (cancelOnCaller)
        {
            FinishCancel();
            return;
        }

        // A registered reader can Kill and WaitForExit from its cancel path.
        // Leave that off the disposing thread and do not wait for it.
        ThreadPool.UnsafeQueueUserWorkItem(
            static (AiProviderUsageCoordinator self) => self.FinishCancel(),
            this,
            preferLocal: false);
    }

    private void FinishCancel()
    {
        CancellationTokenSource? lifetime = null;
        try
        {
            _lifetime.Cancel();
        }
        catch (AggregateException)
        {
            // Reader cancel callbacks can throw. Swallow the aggregate here so
            // the pool thread does not crash the process, and do not log it:
            // callback text can be credential-adjacent.
        }
        finally
        {
            lock (_gate)
            {
                _cancelCompleted = true;
                lifetime = ClaimLifetime();
            }

            lifetime?.Dispose();
        }
    }

    private bool TryRegisterOperation()
    {
        lock (_gate)
        {
            if (_disposed) return false;
            _registeredOperations++;
            return true;
        }
    }

    private void CompleteOperation()
    {
        CancellationTokenSource? lifetime = null;
        lock (_gate)
        {
            _registeredOperations--;
            lifetime = ClaimLifetime();
        }

        lifetime?.Dispose();
    }

    private CancellationTokenSource? ClaimLifetime()
    {
        if (!_disposed || !_cancelCompleted || _registeredOperations != 0 || _lifetimeReleased)
            return null;
        _lifetimeReleased = true;
        return _lifetime;
    }

    private static async Task ObserveCancellation(Task work)
    {
        try
        {
            await work.ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // The discarded timer and refresh tasks treat shutdown as completion.
        }
    }
}
