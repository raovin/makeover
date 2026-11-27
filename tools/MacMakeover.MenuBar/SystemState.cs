using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.Text;
using MacMakeover.Shell;
using Microsoft.Win32;

namespace MacMakeover.MenuBar;

internal enum ConnectionKind
{
    Offline,
    Wifi,
    Ethernet,
    Tethered,
    Vpn
}

internal enum PowerModeKind
{
    Saver,
    Balanced,
    Performance,
    Unknown
}

internal sealed record SystemSnapshot(
    int CpuPercent,
    double UsedMemoryGb,
    double TotalMemoryGb,
    long DownloadBytesPerSecond,
    long UploadBytesPerSecond,
    int BatteryPercent,
    bool OnAcPower,
    bool Charging,
    PowerModeKind PowerMode,
    ConnectionKind Connection,
    string ConnectionName,
    string ActiveApp,
    IReadOnlyList<TrayAppSnapshot> TrayApps,
    AiProviderUsageSnapshot AiUsage)
{
    public bool AiHidden { get; init; }

    public static SystemSnapshot Empty { get; } = new(
        0, 0, 0, 0, 0, 100, true, false, PowerModeKind.Balanced,
        ConnectionKind.Offline, "Offline", "Finder", [], AiProviderUsageSnapshot.Empty);
}

internal sealed class SystemStateProvider : IDisposable
{
    private readonly object _gate = new();
    private readonly System.Threading.Timer _timer;
    private readonly AiProviderUsageCoordinator _aiUsage = new();
    private readonly Dictionary<string, (long Received, long Sent)> _networkSamples = new();
    private SystemSnapshot _snapshot = SystemSnapshot.Empty with { AiHidden = AiVisibilityPreference.IsHidden() };
    private DateTime _networkSampledAt = DateTime.UtcNow;
    private ulong _previousIdle;
    private ulong _previousKernel;
    private ulong _previousUser;
    private string _lastActiveApp = "Finder";
    private string _lastNotificationToken = string.Empty;
    private int _cachedForegroundPid;
    private string _cachedProcessName = string.Empty;
    private string _cachedExecutableDescription = string.Empty;
    private string _cachedFrameHostTitle = string.Empty;
    private int _polling;
    private int _started;
    private int _disposeStarted;
    private bool _eventsSubscribed;
    private volatile bool _disposed;

    public SystemStateProvider()
    {
        _timer = new System.Threading.Timer(_ => Poll(), null, Timeout.Infinite, Timeout.Infinite);
    }

    public event EventHandler? Changed;

    public SystemSnapshot Snapshot
    {
        get
        {
            lock (_gate) return _snapshot;
        }
    }

    public void Start()
    {
        if (_disposed || Interlocked.Exchange(ref _started, 1) != 0) return;
        SubscribeRefreshEvents();
        _aiUsage.Start();
        // Run the first sample on the timer thread too: tray metadata reads must
        // not hold up the UI message loop and its queued AppBar registration.
        // Keep the established cadence and suppress unchanged rendered state.
        _timer.Change(0, 1500);
    }

    private void SubscribeRefreshEvents()
    {
        if (_eventsSubscribed) return;
        NetworkChange.NetworkAvailabilityChanged += OnNetworkAvailabilityChanged;
        SystemEvents.PowerModeChanged += OnPowerModeChanged;
        SystemEvents.SessionSwitch += OnSessionSwitch;
        _eventsSubscribed = true;
    }

    private void OnNetworkAvailabilityChanged(object? sender, NetworkAvailabilityEventArgs args)
    {
        if (!_disposed && args.IsAvailable) _aiUsage.RequestImmediateRefresh();
    }

    private void OnPowerModeChanged(object sender, PowerModeChangedEventArgs args)
    {
        if (!_disposed && args.Mode == PowerModes.Resume) _aiUsage.RequestImmediateRefresh();
    }

    private void OnSessionSwitch(object sender, SessionSwitchEventArgs args)
    {
        if (!_disposed && args.Reason == SessionSwitchReason.SessionUnlock)
            _aiUsage.RequestImmediateRefresh();
    }

    private void Poll()
    {
        if (_disposed || Interlocked.Exchange(ref _polling, 1) != 0) return;
        try
        {
            var cpu = ReadCpuPercent();
            var (usedMemory, totalMemory) = ReadMemory();
            var (connection, interfaceName, received, sent) = ReadNetwork();
            var (down, up) = CalculateNetworkRates(interfaceName, received, sent);
            var power = SystemInformation.PowerStatus;
            var battery = power.BatteryLifePercent < 0
                ? 100
                : Math.Clamp((int)Math.Round(power.BatteryLifePercent * 100), 0, 100);
            var onAcPower = power.PowerLineStatus == PowerLineStatus.Online;
            var charging = power.BatteryChargeStatus.HasFlag(BatteryChargeStatus.Charging);
            var powerMode = ReadPowerMode(onAcPower);
            var activeApp = ReadActiveApp();
            var trayApps = TrayAppProvider.Capture();
            var aiUsage = _aiUsage.Snapshot;

            var snapshot = new SystemSnapshot(
                cpu,
                usedMemory,
                totalMemory,
                down,
                up,
                battery,
                onAcPower,
                charging,
                powerMode,
                connection,
                interfaceName,
                activeApp,
                trayApps,
                aiUsage)
            {
                AiHidden = AiVisibilityPreference.IsHidden()
            };
            var token = BuildRenderedNotificationToken(snapshot, DateTime.Now);
            var raiseChanged = false;
            lock (_gate)
            {
                if (_disposed) return;
                _snapshot = snapshot;
                if (!string.Equals(token, _lastNotificationToken, StringComparison.Ordinal))
                {
                    _lastNotificationToken = token;
                    raiseChanged = true;
                }
            }
            if (raiseChanged && !_disposed) Changed?.Invoke(this, EventArgs.Empty);
        }
        catch (Exception ex)
        {
            AppLog.Write("State poll failed: " + ex.Message);
        }
        finally
        {
            Volatile.Write(ref _polling, 0);
        }
    }

    /// <summary>
    /// Network text buckets identical to the menu bar's FormatRate paint path.
    /// </summary>
    internal static string FormatNetworkRate(long bytesPerSecond)
    {
        if (bytesPerSecond >= 1024L * 1024L) return $"{bytesPerSecond / 1024d / 1024d:0.0}M";
        if (bytesPerSecond >= 1024L) return $"{bytesPerSecond / 1024d:0}K";
        return $"{bytesPerSecond}B";
    }

    /// <summary>
    /// Pure rendered-state token. Changed fires only when this token differs, so
    /// polling continues at the same cadence without full-bar invalidation on noise.
    /// Includes rendered CPU, rounded memory, FormatRate network buckets, battery/
    /// power/connection/app/tray identities, visible provider values, and
    /// minute-resolution clock.
    /// </summary>
    internal static string BuildRenderedNotificationToken(SystemSnapshot snapshot, DateTime localNow)
    {
        var trays = snapshot.TrayApps.Count == 0
            ? string.Empty
            : string.Join('|', snapshot.TrayApps.Select(app =>
                $"{app.Key}\u001e{app.Name}\u001e{app.ExecutablePath}\u001e{(app.Promoted ? '1' : '0')}\u001e{app.IconSnapshotIdentity}\u001e{app.IconGuid?.ToString("D")}\u001e{app.IconSourceIdentity}"));
        var providerUsage = snapshot.AiHidden
            ? "hidden"
            : string.Join('\u001e', snapshot.AiUsage.Codex.RenderedToken, snapshot.AiUsage.Claude.RenderedToken,
                snapshot.AiUsage.Grok.RenderedToken, snapshot.AiUsage.Gemini.RenderedToken);
        return string.Join('\u001f',
            snapshot.CpuPercent.ToString(System.Globalization.CultureInfo.InvariantCulture),
            snapshot.UsedMemoryGb.ToString("0", System.Globalization.CultureInfo.InvariantCulture),
            snapshot.TotalMemoryGb.ToString("0", System.Globalization.CultureInfo.InvariantCulture),
            FormatNetworkRate(snapshot.DownloadBytesPerSecond),
            FormatNetworkRate(snapshot.UploadBytesPerSecond),
            snapshot.BatteryPercent.ToString(System.Globalization.CultureInfo.InvariantCulture),
            snapshot.OnAcPower ? "1" : "0",
            snapshot.Charging ? "1" : "0",
            ((int)snapshot.PowerMode).ToString(System.Globalization.CultureInfo.InvariantCulture),
            ((int)snapshot.Connection).ToString(System.Globalization.CultureInfo.InvariantCulture),
            snapshot.ConnectionName,
            snapshot.ActiveApp,
            trays,
            providerUsage,
            localNow.ToString("yyyy-MM-dd HH:mm", System.Globalization.CultureInfo.InvariantCulture));
    }

    /// <summary>
    /// True when two consecutive polls should raise Changed for the paint path.
    /// </summary>
    internal static bool NotificationTokenChanged(string? previous, string current) =>
        !string.Equals(previous, current, StringComparison.Ordinal);

    private static PowerModeKind ReadPowerMode(bool onAcPower)
    {
        try
        {
            var configuredResult = onAcPower
                ? NativeMethods.PowerGetUserConfiguredACPowerMode(out var configured)
                : NativeMethods.PowerGetUserConfiguredDCPowerMode(out configured);
            var effectiveResult = NativeMethods.PowerGetEffectiveOverlayScheme(out var effective);
            return ResolvePowerMode(configured, configuredResult == 0, effective, effectiveResult == 0);
        }
        catch (EntryPointNotFoundException) { }
        catch (DllNotFoundException) { }
        return PowerModeKind.Unknown;
    }

    internal static PowerModeKind ResolvePowerMode(Guid configured, bool hasConfigured, Guid effective, bool hasEffective)
    {
        var effectiveKind = hasEffective ? ClassifyPowerMode(effective) : PowerModeKind.Unknown;
        if (effectiveKind == PowerModeKind.Saver) return PowerModeKind.Saver;
        if (hasConfigured) return ClassifyPowerMode(configured);
        return effectiveKind;
    }

    internal static PowerModeKind ClassifyPowerMode(Guid mode)
    {
        if (mode == new Guid("961cc777-2547-4f9d-8174-7d86181b8a7a")) return PowerModeKind.Saver;
        if (mode == Guid.Empty || mode == new Guid("381b4222-f694-41f0-9685-ff5bb260df2e"))
        {
            return PowerModeKind.Balanced;
        }
        if (mode == new Guid("ded574b5-45a0-4f42-8737-46345c09c238")) return PowerModeKind.Performance;
        return PowerModeKind.Unknown;
    }

    private int ReadCpuPercent()
    {
        if (!NativeMethods.GetSystemTimes(out var idle, out var kernel, out var user)) return 0;
        var idleTicks = idle.ToUInt64();
        var kernelTicks = kernel.ToUInt64();
        var userTicks = user.ToUInt64();
        if (_previousKernel == 0)
        {
            _previousIdle = idleTicks;
            _previousKernel = kernelTicks;
            _previousUser = userTicks;
            return 0;
        }

        var idleDelta = idleTicks - _previousIdle;
        var totalDelta = kernelTicks - _previousKernel + userTicks - _previousUser;
        _previousIdle = idleTicks;
        _previousKernel = kernelTicks;
        _previousUser = userTicks;
        if (totalDelta == 0) return 0;
        return Math.Clamp((int)Math.Round(100d * (totalDelta - idleDelta) / totalDelta), 0, 100);
    }

    private static (double Used, double Total) ReadMemory()
    {
        var status = new NativeMethods.MemoryStatusEx();
        if (!NativeMethods.GlobalMemoryStatusEx(status)) return (0, 0);
        var total = status.TotalPhys / 1024d / 1024d / 1024d;
        var used = (status.TotalPhys - status.AvailPhys) / 1024d / 1024d / 1024d;
        return (used, total);
    }

    private static (ConnectionKind Kind, string Name, long Received, long Sent) ReadNetwork()
    {
        var active = NetworkInterface.GetAllNetworkInterfaces()
            .Where(network => network.OperationalStatus == OperationalStatus.Up)
            .Where(network => network.NetworkInterfaceType is not NetworkInterfaceType.Loopback and not NetworkInterfaceType.Unknown)
            .ToArray();

        if (active.Length == 0) return (ConnectionKind.Offline, "Offline", 0, 0);

        NetworkInterface? best = null;
        if (NativeMethods.GetBestInterface(BitConverter.ToUInt32(IPAddress.Parse("1.1.1.1").GetAddressBytes()), out var bestIndex) == 0)
        {
            best = active.FirstOrDefault(network =>
            {
                try { return network.GetIPProperties().GetIPv4Properties()?.Index == bestIndex; }
                catch { return false; }
            });
        }

        best ??= active.FirstOrDefault(network => network.NetworkInterfaceType == NetworkInterfaceType.Wireless80211);
        best ??= active.FirstOrDefault();
        if (best is null) return (ConnectionKind.Offline, "Offline", 0, 0);

        var name = string.IsNullOrWhiteSpace(best.Name) ? best.Description : best.Name;
        var searchable = (name + " " + best.Description).ToLowerInvariant();
        var kind = searchable.Contains("wireguard") || searchable.Contains("tailscale") ||
                   searchable.Contains("openvpn") || searchable.Contains("proton") ||
                   searchable.Contains("surfshark") || searchable.Contains("yggdrasil") ||
                   searchable.Contains(" vpn") || best.NetworkInterfaceType is NetworkInterfaceType.Ppp or NetworkInterfaceType.Tunnel
            ? ConnectionKind.Vpn
            : searchable.Contains("rndis") || searchable.Contains("tether") ||
              searchable.Contains("iphone") || searchable.Contains("android") || searchable.Contains("mobile")
                ? ConnectionKind.Tethered
                : best.NetworkInterfaceType == NetworkInterfaceType.Wireless80211
                    ? ConnectionKind.Wifi
                    : ConnectionKind.Ethernet;

        try
        {
            var stats = best.GetIPv4Statistics();
            return (kind, name, stats.BytesReceived, stats.BytesSent);
        }
        catch (NetworkInformationException)
        {
            return (kind, name, 0, 0);
        }
        catch (PlatformNotSupportedException)
        {
            return (kind, name, 0, 0);
        }
    }

    private (long Down, long Up) CalculateNetworkRates(string interfaceName, long received, long sent)
    {
        var now = DateTime.UtcNow;
        var elapsed = Math.Max((now - _networkSampledAt).TotalSeconds, 0.1);
        _networkSampledAt = now;
        if (!_networkSamples.TryGetValue(interfaceName, out var previous))
        {
            _networkSamples.Clear();
            _networkSamples[interfaceName] = (received, sent);
            return (0, 0);
        }

        _networkSamples[interfaceName] = (received, sent);
        return (
            Math.Max(0, (long)((received - previous.Received) / elapsed)),
            Math.Max(0, (long)((sent - previous.Sent) / elapsed)));
    }

    private string ReadActiveApp()
    {
        var window = NativeMethods.GetForegroundWindow();
        if (window == IntPtr.Zero || NativeMethods.IsIconic(window))
        {
            ClearActiveAppCache();
            _lastActiveApp = "Finder";
            return _lastActiveApp;
        }
        NativeMethods.GetWindowThreadProcessId(window, out var processId);
        if (processId == 0) return _lastActiveApp;

        try
        {
            using var process = Process.GetProcessById((int)processId);
            var processName = process.ProcessName;
            if (IsShellOwnedForeground(processName))
            {
                return _lastActiveApp;
            }

            var pid = (int)processId;
            var isFrameHost = processName.Equals("ApplicationFrameHost", StringComparison.OrdinalIgnoreCase);

            // Cache friendly metadata by foreground PID. Skip MainWindowTitle lookups
            // on non-frame cache hits so steady polling does not enumerate windows.
            if (pid == _cachedForegroundPid &&
                string.Equals(processName, _cachedProcessName, StringComparison.OrdinalIgnoreCase))
            {
                if (isFrameHost)
                {
                    var frameTitle = process.MainWindowTitle;
                    if (!string.Equals(frameTitle, _cachedFrameHostTitle, StringComparison.Ordinal))
                    {
                        _cachedFrameHostTitle = frameTitle;
                        _lastActiveApp = FriendlyAppName(processName, frameTitle, _cachedExecutableDescription);
                    }
                }
                return _lastActiveApp;
            }

            var title = process.MainWindowTitle;
            _cachedForegroundPid = pid;
            _cachedProcessName = processName;
            _cachedExecutableDescription = ReadExecutableDescription(process);
            _cachedFrameHostTitle = isFrameHost ? title : string.Empty;
            _lastActiveApp = FriendlyAppName(processName, title, _cachedExecutableDescription);
        }
        catch
        {
            // A process can exit between the foreground query and name lookup.
            // Drop the cache so the next successful poll does not reuse a dead PID label.
            ClearActiveAppCache();
        }
        return _lastActiveApp;
    }

    private void ClearActiveAppCache()
    {
        _cachedForegroundPid = 0;
        _cachedProcessName = string.Empty;
        _cachedExecutableDescription = string.Empty;
        _cachedFrameHostTitle = string.Empty;
    }

    private static bool IsShellOwnedForeground(string processName) =>
        processName.StartsWith("MacMakeover.", StringComparison.OrdinalIgnoreCase) ||
        processName.Equals("seelen-ui", StringComparison.OrdinalIgnoreCase) ||
        processName.Equals("ShellExperienceHost", StringComparison.OrdinalIgnoreCase) ||
        processName.Equals("StartMenuExperienceHost", StringComparison.OrdinalIgnoreCase) ||
        processName.Equals("SearchHost", StringComparison.OrdinalIgnoreCase);

    private static string ReadExecutableDescription(Process process)
    {
        try
        {
            var executablePath = ProcessExecutablePath.TryRead(process);
            if (!string.IsNullOrWhiteSpace(executablePath))
            {
                return FileVersionInfo.GetVersionInfo(executablePath).FileDescription?.Trim() ?? string.Empty;
            }
            return process.MainModule?.FileVersionInfo.FileDescription?.Trim() ?? string.Empty;
        }
        catch
        {
            // Protected and packaged processes can deny MainModule/file metadata access.
            return string.Empty;
        }
    }

    internal static string FriendlyAppName(string processName, string title, string executableDescription = "")
    {
        var mapped = processName.ToLowerInvariant() switch
        {
            "explorer" => "Finder",
            "applicationframehost" => FirstTitleSegment(title),
            "notepad" => "Notepad",
            "mspaint" => "Paint",
            "msedge" => "Microsoft Edge",
            "chrome" => "Google Chrome",
            "firefox" => "Firefox",
            "code" => "Visual Studio Code",
            "rider64" => "Rider",
            "devenv" => "Visual Studio",
            "windowsterminal" => "Terminal",
            "powershell" or "pwsh" => "PowerShell",
            "snippingtool" => "Snipping Tool",
            "teams" or "ms-teams" => "Microsoft Teams",
            "outlook" or "olk" => "Outlook",
            "claude" => "Claude",
            "codex" => "Codex",
            _ => executableDescription
        };
        if (string.IsNullOrWhiteSpace(mapped)) mapped = processName;
        return mapped.Length > 32 ? mapped[..29] + "..." : mapped;
    }

    private static string FirstTitleSegment(string title)
    {
        if (string.IsNullOrWhiteSpace(title)) return string.Empty;
        var separators = new[] { " - ", "\u2014", " | " };
        foreach (var separator in separators)
        {
            var index = title.IndexOf(separator, StringComparison.Ordinal);
            if (index > 0) return title[..index].Trim();
        }
        return title.Trim();
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposeStarted, 1) != 0) return;
        _disposed = true;
        if (_eventsSubscribed)
        {
            NetworkChange.NetworkAvailabilityChanged -= OnNetworkAvailabilityChanged;
            SystemEvents.PowerModeChanged -= OnPowerModeChanged;
            SystemEvents.SessionSwitch -= OnSessionSwitch;
            _eventsSubscribed = false;
        }
        _timer.Dispose();
        _aiUsage.Dispose();
    }
}
