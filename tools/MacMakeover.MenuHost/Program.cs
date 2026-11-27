using System.Diagnostics;
using System.Drawing.Drawing2D;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Text;
using MacMakeover.Shell;

namespace MacMakeover.MenuHost;

internal static class Program
{
    private const string PipeName = "MacMakeover.MenuHost";
    private const string SessionPipeMarker = ".Session.";
    private const string MutexName = "Local\\MacMakeover.MenuHost";
    internal const int MaxPipeCommandLength = 64;
    internal const int PipeClientReadTimeoutMilliseconds = 750;
    internal const int PipeServerCapacity = 8;

    [STAThread]
    private static void Main(string[] args)
    {
        if (args.Any(arg => arg.Equals("--self-test", StringComparison.OrdinalIgnoreCase)))
        {
            RollingLog.SuppressForProcess();
            Environment.ExitCode = RunSelfTest();
            return;
        }
        if (args.Any(arg => arg.Equals("--regression-test", StringComparison.OrdinalIgnoreCase)))
        {
            RollingLog.SuppressForProcess();
            Environment.ExitCode = RunRegressionTest(interactiveAltTab: false);
            return;
        }
        if (args.Any(arg => arg.Equals("--alt-tab-regression-test", StringComparison.OrdinalIgnoreCase)))
        {
            RollingLog.SuppressForProcess();
            Environment.ExitCode = RunRegressionTest(interactiveAltTab: true);
            return;
        }

        using var mutex = new Mutex(initiallyOwned: true, MutexName, out var createdNew);
        var command = args.Length >= 2 && args[0].Equals("--show", StringComparison.OrdinalIgnoreCase)
            ? args[1]
            : string.Empty;

        if (!createdNew)
        {
            if (!string.IsNullOrWhiteSpace(command))
            {
                SendCommand(command, 350);
            }
            return;
        }

        ApplicationConfiguration.Initialize();
        Application.ThreadException += (_, e) => Log("Thread exception: " + e.Exception);
        AppDomain.CurrentDomain.UnhandledException += (_, e) => Log("Unhandled exception: " + e.ExceptionObject);
        using var context = new MenuContext();
        _ = Task.Run(() => RunPipeServerAsync(context));

        if (!string.IsNullOrWhiteSpace(command))
        {
            context.Post(command);
        }

        Application.Run(context);
    }

    private static int RunSelfTest()
    {
        try
        {
            ApplicationConfiguration.Initialize();
            if (MenuForm.FormatSliderValue(-0.1F) != "0%" ||
                MenuForm.FormatSliderValue(0.376F) != "38%" ||
                MenuForm.FormatSliderValue(1.1F) != "100%") return 3;
            return RunVolumeSelfTest(
                VolumeService.GetMasterVolume,
                VolumeService.SetMasterVolume,
                Thread.Sleep,
                Log);
        }
        catch (Exception ex)
        {
            Log("Self-test failed: " + ex);
            return 1;
        }
    }

    internal static int RunVolumeSelfTest(
        Func<float?> readVolume,
        Action<float> setVolume,
        Action<int> delay,
        Action<string> log)
    {
        float? original = null;
        float? changed = null;
        float? restored = null;
        var operationFailed = false;

        try
        {
            original = readVolume();
            if (original is null) return 2;

            var probe = original.Value <= 0.94F ? original.Value + 0.04F : original.Value - 0.04F;
            setVolume(probe);
            delay(120);
            changed = readVolume();
        }
        catch (Exception exception)
        {
            log("Self-test failed: " + exception);
            operationFailed = true;
        }
        finally
        {
            if (original is float originalLevel)
            {
                try
                {
                    setVolume(originalLevel);
                    delay(120);
                    restored = readVolume();
                }
                catch (Exception exception)
                {
                    log("Self-test could not restore the original master volume: " + exception);
                    operationFailed = true;
                }
            }
        }

        if (original is null) return 2;
        if (operationFailed) return 1;

        var probeLevel = original.Value <= 0.94F ? original.Value + 0.04F : original.Value - 0.04F;
        var changedOk = changed is not null && Math.Abs(changed.Value - probeLevel) <= 0.03F;
        var restoredOk = restored is not null && Math.Abs(restored.Value - original.Value) <= 0.03F;
        return changedOk && restoredOk ? 0 : 3;
    }

    internal static bool VolumeRestoreFailureSelfTest()
    {
        const float original = 0.62F;
        var current = original;
        var readCount = 0;
        var writeCount = 0;
        var result = RunVolumeSelfTest(
            () =>
            {
                readCount++;
                if (readCount == 2) throw new IOException("Simulated post-change read failure.");
                return current;
            },
            value =>
            {
                writeCount++;
                current = value;
            },
            _ => { },
            _ => { });

        return result == 1 && writeCount == 2 && Math.Abs(current - original) <= 0.001F;
    }

    private static int CurrentSessionId
    {
        get
        {
            using var process = Process.GetCurrentProcess();
            return process.SessionId;
        }
    }

    internal static string PipeNameForSession(int sessionId) => $"{PipeName}{SessionPipeMarker}{sessionId}";

    private static string CurrentSessionPipeName => PipeNameForSession(CurrentSessionId);

    internal static bool SessionPipeNameSelfTest() =>
        PipeNameForSession(7) == "MacMakeover.MenuHost.Session.7" &&
        PipeNameForSession(7) != PipeNameForSession(8) &&
        PipeNameForSession(0) != PipeName;

    private static int RunRegressionTest(bool interactiveAltTab)
    {
        try
        {
            ApplicationConfiguration.Initialize();
            var original = new IntPtr(10);
            var current = new IntPtr(20);
            var own = new IntPtr(30);
            var validCommand = TryNormalizeCommand("  NETWORK  ", out var normalizedCommand);
            var decisionMatrix =
                MenuForm.ShouldDismissSystemSwitcher(true, TimeSpan.Zero, original, original, own) &&
                !MenuForm.ShouldDismissSystemSwitcher(false, TimeSpan.FromMilliseconds(200), original, current, own) &&
                !MenuForm.ShouldDismissSystemSwitcher(false, TimeSpan.FromMilliseconds(500), original, current, own) &&
                !MenuForm.ShouldDismissSystemSwitcher(false, TimeSpan.FromMilliseconds(500), original, original, own) &&
                !MenuForm.ShouldDismissSystemSwitcher(false, TimeSpan.FromMilliseconds(500), original, own, own) &&
                MenuForm.SleepActionSelfTest() &&
                validCommand && normalizedCommand == "network" &&
                !TryNormalizeCommand("unknown", out _) &&
                !TryNormalizeCommand(new string('x', MaxPipeCommandLength + 1), out _) &&
                SessionPipeNameSelfTest() &&
                VolumeRestoreFailureSelfTest() &&
                BrightnessWriteQueue.SelfTest() &&
                RollingLog.SelfTest() &&
                !NativeMethods.IsAltKeyDown((short)0x0001) &&
                NativeMethods.IsAltKeyDown(unchecked((short)0x8000)) &&
                MenuForm.OutsideClickSelfTest() &&
                MenuForm.SanitizeWifiProfileName("Corp\"Wifi\r\n\0") == "CorpWifi" &&
                MenuForm.TryReadWmiBrightnessSafely() &&
                MenuForm.SliderStateSelfTest() &&
                MenuForm.AiVisibilitySelfTest() &&
                MenuContext.MaxCommandsPerDrain == 1 &&
                PipeServerCapacity >= 2;
            if (!decisionMatrix) return 4;
            if (!interactiveAltTab)
                return RunPipeIsolationSelfTest() ? 0 : 7;

            using var form = MenuForm.CreateApple();
            form.Show();
            NativeMethods.ShowWithoutActivation(form);
            form.Update();
            var shownDeadline = DateTime.UtcNow.AddSeconds(2);
            while (!form.Visible && DateTime.UtcNow < shownDeadline)
            {
                Application.DoEvents();
                Thread.Sleep(20);
            }
            if (!form.Visible) return 5;

            NativeMethods.PressAltTab(() =>
            {
                var altHeldDeadline = DateTime.UtcNow.AddMilliseconds(500);
                while (form.Visible && DateTime.UtcNow < altHeldDeadline)
                {
                    Application.DoEvents();
                    Thread.Sleep(10);
                }
            });
            var closeDeadline = DateTime.UtcNow.AddSeconds(2);
            while (form.Visible && DateTime.UtcNow < closeDeadline)
            {
                Application.DoEvents();
                Thread.Sleep(20);
            }
            return form.Visible ? 6 : 0;
        }
        catch (Exception exception)
        {
            Log("Regression test failed: " + exception);
            return 1;
        }
    }

    internal static void Log(string message)
    {
        var path = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "MacMakeover",
            "menu-host.log");
        RollingLog.AppendLine(path, $"{DateTime.Now:s} {message}");
    }

    internal static bool TryNormalizeCommand(string? rawCommand, out string command)
    {
        command = string.Empty;
        if (string.IsNullOrWhiteSpace(rawCommand) || rawCommand.Length > MaxPipeCommandLength)
            return false;

        command = rawCommand.Trim().ToLowerInvariant();
        return command is "apple" or "control" or "network" or "bluetooth" or "desktop";
    }

    private static Task RunPipeServerAsync(MenuContext context) =>
        RunPipeServerAsync(context, CurrentSessionPipeName);

    private static async Task RunPipeServerAsync(MenuContext context, string pipeName)
    {
        while (!context.IsDisposed)
        {
            NamedPipeServerStream? server = null;
            try
            {
                server = new NamedPipeServerStream(
                    pipeName,
                    PipeDirection.In,
                    PipeServerCapacity,
                    PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await server.WaitForConnectionAsync(context.Token).ConfigureAwait(false);
                _ = HandlePipeClientAsync(server, context);
                server = null;
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (ObjectDisposedException)
            {
                if (context.IsDisposed) return;
            }
            catch
            {
                await Task.Delay(150).ConfigureAwait(false);
            }
            finally
            {
                server?.Dispose();
            }
        }
    }

    private static async Task HandlePipeClientAsync(NamedPipeServerStream server, MenuContext context)
    {
        await using (server)
        {
            try
            {
                using var reader = new StreamReader(server, Encoding.UTF8, leaveOpen: true);
                using var readTimeout = CancellationTokenSource.CreateLinkedTokenSource(context.Token);
                readTimeout.CancelAfter(PipeClientReadTimeoutMilliseconds);
                var command = await ReadBoundedCommandAsync(reader, readTimeout.Token).ConfigureAwait(false);
                if (!string.IsNullOrWhiteSpace(command))
                {
                    context.Post(command);
                }
            }
            catch (OperationCanceledException)
            {
                // The host is shutting down; the listener will cancel all clients.
            }
            catch (IOException exception)
            {
                Log("Pipe client failed: " + exception.Message);
            }
            catch (ObjectDisposedException)
            {
                // Shutdown can dispose a client while its bounded read is pending.
            }
            catch (Exception exception)
            {
                Log("Pipe client failed: " + exception.Message);
            }
        }
    }

    private static async Task<string?> ReadBoundedCommandAsync(
        StreamReader reader,
        CancellationToken cancellationToken)
    {
        var buffer = new char[MaxPipeCommandLength + 1];
        var length = 0;
        while (length < buffer.Length)
        {
            var read = await reader.ReadAsync(
                buffer.AsMemory(length, buffer.Length - length),
                cancellationToken).ConfigureAwait(false);
            if (read == 0) break;

            var newline = Array.IndexOf(buffer, '\n', length, read);
            if (newline >= 0)
                return new string(buffer, 0, newline).TrimEnd('\r');

            length += read;
        }

        // Reject an overlong line without retaining or dispatching it. The client
        // stream is disposed by the caller, so the unread tail cannot be reused.
        return length <= MaxPipeCommandLength ? new string(buffer, 0, length) : null;
    }

    internal static bool SendCommand(string command, int timeoutMs)
        => SendCommand(CurrentSessionPipeName, command, timeoutMs);

    private static bool SendCommand(string pipeName, string command, int timeoutMs)
    {
        if (!TryNormalizeCommand(command, out var normalizedCommand)) return false;
        try
        {
            using var client = new NamedPipeClientStream(
                ".",
                pipeName,
                PipeDirection.Out,
                PipeOptions.CurrentUserOnly);
            client.Connect(timeoutMs);
            using var writer = new StreamWriter(client, Encoding.UTF8) { AutoFlush = true };
            writer.WriteLine(normalizedCommand);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static bool SendRawCommand(string pipeName, string payload, int timeoutMs)
    {
        try
        {
            using var client = new NamedPipeClientStream(
                ".",
                pipeName,
                PipeDirection.Out,
                PipeOptions.CurrentUserOnly);
            client.Connect(timeoutMs);
            using var writer = new StreamWriter(client, Encoding.UTF8) { AutoFlush = true };
            writer.Write(payload);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static bool RunPipeIsolationSelfTest()
    {
        var pipeName = "MacMakeover.MenuHost.Test." + Guid.NewGuid().ToString("N");
        MenuContext? context = null;
        Task? server = null;
        Task? flood = null;
        CancellationTokenSource? floodStop = null;
        Exception? uiFailure = null;
        var contextReady = new ManualResetEventSlim(false);
        var uiStopped = new ManualResetEventSlim(false);
        var heartbeatTicks = 0;
        var handledCommands = 0;
        var uiThread = new Thread(() =>
        {
            try
            {
                using var localContext = new MenuContext(_ => Interlocked.Increment(ref handledCommands));
                using var heartbeat = new System.Windows.Forms.Timer { Interval = 20 };
                heartbeat.Tick += (_, _) => Interlocked.Increment(ref heartbeatTicks);
                context = localContext;
                contextReady.Set();
                heartbeat.Start();
                Application.Run(localContext);
            }
            catch (Exception exception)
            {
                uiFailure = exception;
                contextReady.Set();
            }
            finally
            {
                uiStopped.Set();
            }
        })
        {
            IsBackground = true,
            Name = "MenuHost isolated regression UI"
        };
        uiThread.SetApartmentState(ApartmentState.STA);
        uiThread.Start();

        var idleClients = new List<NamedPipeClientStream>();
        try
        {
            if (!contextReady.Wait(2000) || context is null || uiFailure is not null)
                return false;

            server = RunPipeServerAsync(context, pipeName);

            // Eight clients that never send a newline must be released by the
            // per-client timeout, allowing a ninth client to connect afterward.
            for (var index = 0; index < PipeServerCapacity; index++)
            {
                var idle = new NamedPipeClientStream(
                    ".",
                    pipeName,
                    PipeDirection.Out,
                    PipeOptions.CurrentUserOnly);
                idle.Connect(500);
                idleClients.Add(idle);
            }

            Thread.Sleep(PipeClientReadTimeoutMilliseconds + 200);

            // Keep the eight idle clients open while connecting the ninth. If
            // the server-side read timeout regresses, this connect will fail.
            var handledBeforeValid = Volatile.Read(ref handledCommands);
            var validAfterIdle = SendCommand(pipeName, "network", 500);
            var validDeadline = DateTime.UtcNow.AddSeconds(1);
            while (Volatile.Read(ref handledCommands) == handledBeforeValid &&
                   DateTime.UtcNow < validDeadline)
            {
                Thread.Sleep(10);
            }

            var handledAfterValid = Volatile.Read(ref handledCommands);
            var invalidWasTransportAccepted = SendRawCommand(pipeName, "not-a-menu-command\n", 500);
            var oversizedWasAcceptedByTransport = SendRawCommand(
                pipeName,
                new string('x', MaxPipeCommandLength + 10) + "\n",
                500);
            Thread.Sleep(100);
            var handledAfterInvalid = Volatile.Read(ref handledCommands);

            for (var index = 0; index < 32; index++)
            {
                SendCommand(pipeName, index % 2 == 0 ? "network" : "bluetooth", 500);
            }

            Thread.Sleep(100);
            var pipeChecks = validAfterIdle &&
                             handledAfterValid > handledBeforeValid &&
                             invalidWasTransportAccepted &&
                             oversizedWasAcceptedByTransport &&
                             handledAfterInvalid == handledAfterValid &&
                             context.PendingCommandCount <= MenuContext.MaxPendingCommands;

            // Keep a valid command producer active while the isolated UI thread
            // drains. A timer heartbeat must continue to tick, and the injected
            // handler makes this test side-effect-free: no real menu is opened.
            var heartbeatBeforeFlood = Volatile.Read(ref heartbeatTicks);
            var handledBeforeFlood = Volatile.Read(ref handledCommands);
            floodStop = new CancellationTokenSource();
            flood = Task.Run(() =>
            {
                var index = 0;
                var commands = new[] { "apple", "control", "network", "bluetooth", "desktop" };
                while (!floodStop.IsCancellationRequested)
                {
                    context.Post(commands[index++ % commands.Length]);
                    Thread.Yield();
                }
            });
            Thread.Sleep(300);
            floodStop.Cancel();
            try { flood.Wait(2000); } catch { }

            var heartbeatAfterFlood = Volatile.Read(ref heartbeatTicks);
            var handledAfterFlood = Volatile.Read(ref handledCommands);
            var uiYieldChecks = heartbeatAfterFlood > heartbeatBeforeFlood &&
                                handledAfterFlood > handledBeforeFlood &&
                                context.PendingCommandCount <= MenuContext.MaxPendingCommands;

            return pipeChecks && uiYieldChecks && uiFailure is null;
        }
        catch
        {
            return false;
        }
        finally
        {
            floodStop?.Cancel();
            try { flood?.Wait(2000); } catch { }
            foreach (var idle in idleClients) idle.Dispose();
            context?.RequestExitForTest();
            if (context is not null)
            {
                try { uiStopped.Wait(2000); } catch { }
            }
            if (server is not null)
            {
                try { server.GetAwaiter().GetResult(); } catch { }
            }
            if (uiThread.IsAlive)
            {
                try { uiThread.Join(1000); } catch { }
            }
            floodStop?.Dispose();
            contextReady.Dispose();
            uiStopped.Dispose();
        }
    }
}

internal sealed class MenuContext : ApplicationContext
{
    internal const int MaxPendingCommands = 8;
    internal const int MaxCommandsPerDrain = 1;
    internal const int CommandDrainIntervalMilliseconds = 10;
    private readonly CancellationTokenSource _cts = new();
    private readonly Control _invoker = new();
    private readonly object _commandGate = new();
    private readonly Queue<string> _pendingCommands = new();
    private readonly System.Windows.Forms.Timer _commandDrainTimer;
    private readonly Action<string>? _commandHandler;
    private Form? _current;
    private bool _commandDrainScheduled;
    private bool _managedResourcesDisposed;

    public MenuContext(Action<string>? commandHandler = null)
    {
        _commandHandler = commandHandler;
        _commandDrainTimer = new System.Windows.Forms.Timer
        {
            Interval = CommandDrainIntervalMilliseconds
        };
        _commandDrainTimer.Tick += (_, _) => DrainCommands();
        _invoker.CreateControl();
    }

    public CancellationToken Token => _cts.Token;

    public bool IsDisposed { get; private set; }

    internal int PendingCommandCount
    {
        get
        {
            lock (_commandGate) return _pendingCommands.Count;
        }
    }

    internal void RequestExitForTest()
    {
        try
        {
            if (!_invoker.IsDisposed)
                _invoker.BeginInvoke(new Action(ExitThread));
        }
        catch (ObjectDisposedException)
        {
        }
        catch (InvalidOperationException)
        {
        }
    }

    public void Post(string command)
    {
        if (!Program.TryNormalizeCommand(command, out var normalizedCommand))
            return;

        var scheduleDrain = false;
        lock (_commandGate)
        {
            if (IsDisposed || _invoker.IsDisposed) return;
            if (_pendingCommands.Contains(normalizedCommand) ||
                _pendingCommands.Count >= MaxPendingCommands)
            {
                return;
            }

            _pendingCommands.Enqueue(normalizedCommand);
            if (!_commandDrainScheduled)
            {
                _commandDrainScheduled = true;
                scheduleDrain = true;
            }
        }

        if (!scheduleDrain) return;
        Program.Log("Post " + normalizedCommand);
        try
        {
            // BeginInvoke is used exactly once to arm the timer. Subsequent work
            // resumes on a later timer message rather than recursively adding
            // callbacks to WinForms' marshaled-callback queue.
            _invoker.BeginInvoke(new Action(ArmCommandDrain));
        }
        catch (ObjectDisposedException)
        {
            lock (_commandGate) _commandDrainScheduled = false;
        }
        catch (InvalidOperationException)
        {
            lock (_commandGate) _commandDrainScheduled = false;
        }
    }

    private void ArmCommandDrain()
    {
        if (IsDisposed || _invoker.IsDisposed)
        {
            lock (_commandGate) _commandDrainScheduled = false;
            return;
        }

        lock (_commandGate)
        {
            if (_pendingCommands.Count == 0)
            {
                _commandDrainScheduled = false;
                return;
            }
        }

        _commandDrainTimer.Start();
    }

    private void DrainCommands()
    {
        string command;
        lock (_commandGate)
        {
            if (_pendingCommands.Count == 0)
            {
                _commandDrainScheduled = false;
                _commandDrainTimer.Stop();
                return;
            }
            command = _pendingCommands.Dequeue();
        }

        try
        {
            (_commandHandler ?? ShowCommand)(command);
        }
        catch (Exception exception)
        {
            Program.Log("Command handler failed: " + exception.Message);
        }

        lock (_commandGate)
        {
            if (_pendingCommands.Count == 0)
            {
                _commandDrainScheduled = false;
                _commandDrainTimer.Stop();
            }
        }
    }

    private void ShowCommand(string command)
    {
        try
        {
            if (!Program.TryNormalizeCommand(command, out var normalizedCommand))
            {
                Program.Log("Ignored invalid queued menu command");
                return;
            }

            Program.Log("ShowCommand " + normalizedCommand);
            var previous = _current;
            _current = null;
            previous?.Close();
            if (previous is { IsDisposed: false })
            {
                previous.Dispose();
            }

            if (normalizedCommand == "desktop")
            {
                MenuForm.ToggleDesktop();
                return;
            }

            _current = normalizedCommand switch
            {
                "apple" => MenuForm.CreateApple(),
                "control" => MenuForm.CreateControlCenter(),
                "network" => MenuForm.CreateNetwork(),
                "bluetooth" => MenuForm.CreateBluetooth(),
                _ => null
            };

            if (_current is null) return;
            Program.Log($"Created {_current.Text} at {_current.Left},{_current.Top} size {_current.Width}x{_current.Height}");
            var shown = _current;
            shown.FormClosed += (_, _) =>
            {
                if (ReferenceEquals(_current, shown))
                {
                    _current = null;
                }
            };
            shown.Show();
            BringShownMenuForward(shown);
            shown.Invalidate(invalidateChildren: true);
            shown.Update();
            shown.Refresh();
            Program.Log($"Shown {shown.Text}, visible={shown.Visible}, handle={shown.Handle}");
        }
        catch (Exception ex)
        {
            Program.Log("ShowCommand failed: " + ex);
        }
    }

    private static void BringShownMenuForward(Form form)
    {
        NativeMethods.ShowWithoutActivation(form);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing && !_managedResourcesDisposed)
        {
            _managedResourcesDisposed = true;
            IsDisposed = true;
            lock (_commandGate)
            {
                _pendingCommands.Clear();
                _commandDrainScheduled = false;
            }
            _commandDrainTimer.Stop();
            _commandDrainTimer.Dispose();
            _cts.Cancel();
            _current?.Dispose();
            _invoker.Dispose();
            _cts.Dispose();
        }
        base.Dispose(disposing);
    }
}

internal sealed class MenuForm : Form
{
    private static readonly BrightnessWriteQueue BrightnessWrites = new(
        WmiBrightness.SetPercent,
        exception => Program.Log("SetBrightness failed: " + exception.Message));
    private readonly Color _panel = Color.FromArgb(26, 29, 34);
    private readonly Color _panelTop = Color.FromArgb(34, 38, 44);
    private readonly Color _panelBottom = Color.FromArgb(25, 28, 33);
    private readonly Color _panelBorder = Color.FromArgb(62, 69, 78);
    private readonly Color _card = Color.FromArgb(41, 45, 51);
    private readonly Color _cardHover = Color.FromArgb(49, 54, 61);
    private readonly Color _hover = Color.FromArgb(47, 53, 61);
    private readonly Color _separator = Color.FromArgb(53, 60, 68);
    private readonly Color _primaryText = Color.FromArgb(241, 243, 246);
    private readonly Color _secondaryText = Color.FromArgb(178, 185, 194);
    private readonly List<MenuRow> _rows = [];
    private readonly System.Windows.Forms.Timer _outsideClickTimer;
    private readonly System.Windows.Forms.Timer _systemSwitchTimer;
    private readonly Font _regularFont;
    private readonly Font _boldFont;
    private readonly Font _smallFont;
    private readonly Font _smallBoldFont;
    private readonly Font _iconFont;
    private readonly CancellationTokenSource _lifetimeCts = new();
    private readonly Screen _targetScreen;
    private readonly int _logicalWidth;
    private bool _anchorRight;
    private int _logicalTop = 24;
    private int _logicalMargin = 8;
    private DateTime _shownAt;
    private IntPtr _foregroundAtShown;
    private bool _wasLeftMouseDown;
    private bool _sawLeftButtonUpAfterShow;
    private bool _hasShown;
    private bool _managedResourcesDisposed;
    private int _hoverIndex = -1;
    private int _dragRow = -1;

    private MenuForm(int width)
    {
        // We scale every owner-drawn constant ourselves via LogicalToDeviceUnits, so the
        // framework must NOT also auto-scale (that would double-apply DPI).
        AutoScaleMode = AutoScaleMode.None;
        BackColor = _panel;
        // Fonts are in points, so GDI already renders them at the correct physical size per DPI.
        _regularFont = new Font("Segoe UI", 9.7F, FontStyle.Regular, GraphicsUnit.Point);
        _boldFont = new Font("Segoe UI", 9.8F, FontStyle.Bold, GraphicsUnit.Point);
        _smallFont = new Font("Segoe UI", 8.3F, FontStyle.Regular, GraphicsUnit.Point);
        _smallBoldFont = new Font("Segoe UI", 8.6F, FontStyle.Bold, GraphicsUnit.Point);
        _iconFont = new Font("Segoe Fluent Icons", 11F, FontStyle.Regular, GraphicsUnit.Point);
        Font = _regularFont;
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        // Capture the initiating pointer's monitor before the handle exists. Setting an
        // initial location on that monitor also lets WinForms create the handle at the
        // correct per-monitor DPI instead of creating on primary and moving afterward.
        _targetScreen = Screen.FromPoint(System.Windows.Forms.Cursor.Position);
        Location = _targetScreen.Bounds.Location;
        // Menus must never sit above system surfaces such as Alt+Tab or the Snipping
        // Tool capture overlay. HWND_TOP is enough to place this popup above the
        // current app while keeping it in the normal (non-topmost) z-order band.
        TopMost = false;
        _logicalWidth = width;
        KeyPreview = true;
        DoubleBuffered = true;

        _outsideClickTimer = new System.Windows.Forms.Timer { Interval = 25 };
        _outsideClickTimer.Tick += (_, _) => CloseAfterOutsideClick();
        _systemSwitchTimer = new System.Windows.Forms.Timer { Interval = 25 };
        _systemSwitchTimer.Tick += (_, _) => CloseIfSystemSwitcherStarts();
        Shown += (_, _) =>
        {
            _shownAt = DateTime.UtcNow;
            _foregroundAtShown = NativeMethods.GetForegroundWindowHandle();
            _wasLeftMouseDown = (Control.MouseButtons & MouseButtons.Left) == MouseButtons.Left;
            _sawLeftButtonUpAfterShow = !_wasLeftMouseDown;
            _hasShown = true;
            _outsideClickTimer.Start();
            _systemSwitchTimer.Start();
        };
        FormClosed += (_, _) =>
        {
            _outsideClickTimer.Dispose();
            _systemSwitchTimer.Dispose();
        };
        KeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.Escape)
            {
                Close();
            }
        };
        // Do not close on Deactivate. Seelen, shell URI launches, screenshot tools, and
        // the desktop compositor can briefly take focus away from a just-opened menu,
        // which made the Control Center vanish before it ever painted. The timer below
        // still handles normal click-away dismissal.
    }

    protected override bool ShowWithoutActivation => true;

    protected override CreateParams CreateParams
    {
        get
        {
            const int wsExToolWindow = 0x00000080;
            const int wsExNoActivate = 0x08000000;
            var cp = base.CreateParams;
            cp.ExStyle |= wsExToolWindow | wsExNoActivate;
            return cp;
        }
    }

    // All size/position math depends on DeviceDpi, which is only correct once the handle exists.
    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        NativeMethods.ApplyRoundedDarkChrome(Handle);
        Padding = new Padding(LogicalToDeviceUnits(10));
        Width = LogicalToDeviceUnits(_logicalWidth);
        FitHeight();

        // Screen bounds and window Location share the same physical coordinate space in
        // this DPI-aware process. Anchor to the screen that contained the initiating
        // pointer, not always to primary. Do NOT rescale Right by 96/DeviceDpi.
        var screen = _targetScreen.Bounds;
        var x = _anchorRight
            ? screen.Right - Width - LogicalToDeviceUnits(_logicalMargin)
            : screen.Left + LogicalToDeviceUnits(_logicalMargin);
        var top = screen.Top + LogicalToDeviceUnits(_logicalTop);
        Location = new Point(x, top);
        Program.Log($"Positioned {Text} at {Location.X},{Location.Y} on {_targetScreen.DeviceName} {screen.Width}x{screen.Height} dpi={DeviceDpi}");
    }

    protected override void OnPaintBackground(PaintEventArgs e)
    {
        using var brush = new LinearGradientBrush(ClientRectangle, _panelTop, _panelBottom, LinearGradientMode.Vertical);
        e.Graphics.FillRectangle(brush, ClientRectangle);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;

        var y = Padding.Top;
        for (var i = 0; i < _rows.Count; i++)
        {
            var row = _rows[i];
            if (!row.Visible) continue;
            var height = LogicalToDeviceUnits(row.Height);
            var rect = new Rectangle(Padding.Left, y, ClientSize.Width - Padding.Horizontal, height);

            switch (row.Kind)
            {
                case MenuRowKind.Header:
                    DrawHeader(e.Graphics, rect, row);
                    break;
                case MenuRowKind.Card:
                    DrawCard(e.Graphics, rect, row, i == _hoverIndex);
                    break;
                case MenuRowKind.IconCard:
                    DrawIconCard(e.Graphics, rect, row, i == _hoverIndex);
                    break;
                case MenuRowKind.Slider:
                    DrawSlider(e.Graphics, rect, row);
                    break;
                case MenuRowKind.Separator:
                    using (var pen = new Pen(_separator))
                    {
                        var lineY = rect.Top + (rect.Height / 2);
                        e.Graphics.DrawLine(pen, rect.Left + LogicalToDeviceUnits(8), lineY, rect.Right - LogicalToDeviceUnits(8), lineY);
                    }
                    break;
                default:
                    DrawItem(e.Graphics, rect, row, i == _hoverIndex);
                    break;
            }

            y += height;
        }

        var borderRect = Rectangle.Inflate(ClientRectangle, -1, -1);
        using var borderPath = RoundedRect(borderRect, LogicalToDeviceUnits(12));
        using var borderPen = new Pen(_panelBorder);
        e.Graphics.DrawPath(borderPen, borderPath);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (_dragRow >= 0)
        {
            UpdateSliderFromX(_dragRow, e.X, commit: false);
            return;
        }

        var hit = HitTest(e.Location);
        if (hit == _hoverIndex) return;

        _hoverIndex = hit;
        Cursor = hit >= 0 && (_rows[hit].Action is not null || _rows[hit].Kind == MenuRowKind.Slider) ? Cursors.Hand : Cursors.Default;
        Invalidate();
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        if (_hoverIndex == -1) return;

        _hoverIndex = -1;
        Cursor = Cursors.Default;
        Invalidate();
    }

    protected override void OnMouseClick(MouseEventArgs e)
    {
        base.OnMouseClick(e);
        if (e.Button != MouseButtons.Left) return;

        var hit = HitTest(e.Location);
        var action = hit >= 0 ? _rows[hit].Action : null;
        if (action is null) return;

        Close();
        action();
    }

    public static MenuForm CreateApple(bool anchorRight = false, string? aiVisibilityPath = null)
    {
        var form = new MenuForm(248);
        form.Text = "Apple Menu";
        form._anchorRight = anchorRight;
        form.AddItem("About This Mac", () => Start("msinfo32.exe"));
        form.AddSeparator();
        form.AddItem("System Settings...", () => Start("ms-settings:"));
        form.AddItem("App Store", () => Start("ms-windows-store://home"));
        var aiHidden = AiVisibilityPreference.IsHidden(aiVisibilityPath);
        form.AddItem(aiHidden ? "Show AI" : "Hide AI", () => SetAiVisibility(!aiHidden, aiVisibilityPath));
        form.AddSeparator();
        form.AddItem("Recent Items", null, ">");
        form.AddSeparator();
        form.AddItem("Force Quit...", () => Start("taskmgr.exe"), "Ctrl+Shift+Esc");
        form.AddSeparator();
        form.AddItem("Sleep...", ConfirmSleep);
        form.AddItem("Restart...", () => Confirm("Restart", "Restart this PC now?", "shutdown.exe", "/r /t 0"));
        form.AddItem("Shut Down...", () => Confirm("Shut Down", "Shut down this PC now?", "shutdown.exe", "/s /t 0"));
        form.AddSeparator();
        form.AddItem("Lock Screen", () => Start("rundll32.exe", "user32.dll,LockWorkStation"));
        form.AddItem($"Log Out {FriendlyUserName()}...", () => Confirm("Log Out", "Sign out now?", "shutdown.exe", "/l"));
        return form;
    }

    private static void SetAiVisibility(bool hidden, string? path)
    {
        try { AiVisibilityPreference.SetHidden(hidden, path); }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Program.Log("Could not save AI visibility: " + exception.Message);
            MessageBox.Show("Could not save the AI visibility setting.", hidden ? "Hide AI" : "Show AI",
                MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    internal static bool AiVisibilitySelfTest()
    {
        var directory = Directory.CreateTempSubdirectory("macmakeover-ai-visibility-");
        var path = Path.Combine(directory.FullName, "config", "hide-ai");
        try
        {
            using (var menu = CreateApple(aiVisibilityPath: path))
            {
                if (AiVisibilityPreference.IsHidden(path)) return false;
                var hide = menu._rows.Single(row => row.Label == "Hide AI").Action;
                if (hide is null) return false;
                hide();
            }
            if (!AiVisibilityPreference.IsHidden(path)) return false;

            using (var menu = CreateApple(aiVisibilityPath: path))
            {
                var show = menu._rows.Single(row => row.Label == "Show AI").Action;
                if (show is null) return false;
                show();
            }
            using var restoredMenu = CreateApple(aiVisibilityPath: path);
            return !AiVisibilityPreference.IsHidden(path) && restoredMenu._rows.Any(row => row.Label == "Hide AI");
        }
        finally
        {
            // Only clean up the files and directories created by this test.
            if (File.Exists(path)) File.Delete(path);
            var config = Path.GetDirectoryName(path)!;
            if (Directory.Exists(config)) Directory.Delete(config);
            directory.Delete();
        }
    }

    public static MenuForm CreateControlCenter()
    {
        var form = new MenuForm(292);
        form.Text = "Control Center";
        form._anchorRight = true;
        form.AddHeader("Control Center", GetBatterySummary());

        // Live tiles + working sliders are the point of this panel - keep them.
        // (The Display slider drives real WMI brightness; Sound drives Core Audio.)
        var wifi = form.AddIconCard("", "Wi-Fi", "Checking...", active: false, () => Program.SendCommand("network", 350));
        var bluetooth = form.AddIconCard("", "Bluetooth", "Checking...", active: false, () => Program.SendCommand("bluetooth", 350));

        var brightnessSlider = new SliderInfo
        {
            Glyph = "",
            Value = 0.5f,
            OnCommit = value => SetBrightnessAsync((int)Math.Round(value * 100))
        };
        form.AddSlider("Display", brightnessSlider);

        var volumeSlider = new SliderInfo
        {
            Glyph = "",
            Value = VolumeService.GetMasterVolume() ?? 0.5f,
            OnChange = VolumeService.SetMasterVolume
        };
        form.AddSlider("Sound", volumeSlider);

        form.AddSeparator();
        form.AddItem("System Settings...", () => Start("ms-settings:"));
        form.AddItem("Show Desktop", ToggleDesktop);
        form.AddSeparator();
        form.AddItem("Lock Screen", () => Start("rundll32.exe", "user32.dll,LockWorkStation"));
        form.AddItem("Sleep...", ConfirmSleep);
        form.AddItem("Restart...", () => Confirm("Restart", "Restart this PC now?", "shutdown.exe", "/r /t 0"));
        form.AddItem("Shut Down...", () => Confirm("Shut Down", "Shut down this PC now?", "shutdown.exe", "/s /t 0"));

        form.Shown += (_, _) => form.LoadControlCenterStateAsync(wifi, bluetooth, brightnessSlider);
        return form;
    }

    public static MenuForm CreateNetwork()
    {
        var form = new MenuForm(292);
        form.Text = "Network";
        form._anchorRight = true;

        var header = form.AddHeader("Wi-Fi", "Scanning...");
        form.AddItem("Wi-Fi Settings...", () => Start("ms-settings:network-wifi"));
        form.AddItem("Network Settings...", () => Start("ms-settings:network"));
        form.AddSeparator();

        var networkRows = new List<MenuRow>();
        for (var index = 0; index < 7; index++)
        {
            var row = form.AddItem(index == 0 ? "Scanning..." : string.Empty, null);
            row.Visible = index == 0;
            networkRows.Add(row);
        }

        form.AddSeparator();
        form.AddItem("Refresh", () => Program.SendCommand("network", 350));
        form.Shown += (_, _) => form.LoadNetworkStateAsync(header, networkRows);
        return form;
    }

    public static MenuForm CreateBluetooth()
    {
        var form = new MenuForm(292);
        form.Text = "Bluetooth";
        form._anchorRight = true;

        var header = form.AddHeader("Bluetooth", "Checking...");
        form.AddItem("Bluetooth Settings...", () => Start("ms-settings:bluetooth"));
        form.AddItem("Paired Devices...", () => Start("ms-settings:connecteddevices"));
        form.AddItem("Add Device...", () => Start("ms-settings:bluetooth"));
        form.AddSeparator();
        form.AddItem("Refresh", () => Program.SendCommand("bluetooth", 350));
        form.Shown += (_, _) => form.LoadBluetoothStateAsync(header);
        return form;
    }

    // Fill Wi-Fi SSID, Bluetooth state, and current brightness in the background so the
    // panel opens instantly and enriches itself a beat later.
    private void LoadControlCenterStateAsync(MenuRow wifi, MenuRow bluetooth, SliderInfo brightness)
    {
        var cancellationToken = _lifetimeCts.Token;
        _ = UpdateControlCardAsync(
            () => ReadWifiSsid(cancellationToken),
            ssid =>
            {
                wifi.Detail = ssid ?? "Not connected";
                wifi.Active = ssid is not null;
            },
            cancellationToken);
        _ = UpdateControlCardAsync(
            () => ReadBluetoothOn(cancellationToken),
            enabled =>
            {
                bluetooth.Detail = enabled ? "On" : "Off";
                bluetooth.Active = enabled;
            },
            cancellationToken);
        _ = UpdateControlCardAsync(
            () => ReadBrightnessPercent(cancellationToken),
            percent =>
            {
                if (percent is { } value) brightness.ApplyInitialValue(value / 100f);
            },
            cancellationToken);
    }

    private async Task UpdateControlCardAsync<T>(Func<T> read, Action<T> apply, CancellationToken cancellationToken)
    {
        try
        {
            var value = await Task.Run(read, cancellationToken).ConfigureAwait(false);
            if (cancellationToken.IsCancellationRequested || IsDisposed || Disposing) return;
            BeginInvoke(() =>
            {
                if (cancellationToken.IsCancellationRequested || IsDisposed || Disposing) return;
                apply(value);
                Invalidate();
            });
        }
        catch (OperationCanceledException)
        {
            // Closing the panel cancels its state probes.
        }
        catch (Exception ex)
        {
            Program.Log("Control Center state probe failed: " + ex.Message);
        }
    }

    private async void LoadNetworkStateAsync(MenuRow header, IReadOnlyList<MenuRow> rows)
    {
        var cancellationToken = _lifetimeCts.Token;
        try
        {
            var ssidTask = Task.Run(() => ReadWifiSsid(cancellationToken), cancellationToken);
            var networksTask = Task.Run(() => ReadWifiNetworks(cancellationToken)
                .Where(name => !string.IsNullOrWhiteSpace(name))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Take(rows.Count)
                .ToList(), cancellationToken);
            await Task.WhenAll(ssidTask, networksTask).ConfigureAwait(false);
            var currentSsid = await ssidTask.ConfigureAwait(false);
            var networks = await networksTask.ConfigureAwait(false);

            if (cancellationToken.IsCancellationRequested || IsDisposed || Disposing) return;
            BeginInvoke(() =>
            {
                if (cancellationToken.IsCancellationRequested || IsDisposed || Disposing) return;
                header.Detail = currentSsid is null ? "Not connected" : $"Connected to {currentSsid}";
                var visibleCount = Math.Min(rows.Count, Math.Max(networks.Count, 1));
                for (var index = 0; index < rows.Count; index++)
                {
                    var row = rows[index];
                    row.Visible = index < visibleCount;
                    if (!row.Visible) continue;

                    if (networks.Count == 0)
                    {
                        row.Label = "No nearby networks found";
                        row.Shortcut = string.Empty;
                        row.Action = null;
                        continue;
                    }

                    var network = networks[index];
                    row.Label = network;
                    row.Shortcut = network.Equals(currentSsid, StringComparison.OrdinalIgnoreCase) ? "Connected" : string.Empty;
                    row.Action = () => ConnectWifiProfileAsync(network);
                }
                FitHeight();
                Invalidate();
            });
        }
        catch (OperationCanceledException)
        {
            // Panel closed while probing Wi-Fi.
        }
        catch (Exception ex)
        {
            Program.Log("Network state probe failed: " + ex.Message);
        }
    }

    private void LoadBluetoothStateAsync(MenuRow header)
    {
        var cancellationToken = _lifetimeCts.Token;
        _ = Task.Run(() =>
        {
            try
            {
                var enabled = ReadBluetoothOn(cancellationToken);
                if (cancellationToken.IsCancellationRequested || IsDisposed || Disposing) return;
                BeginInvoke(() =>
                {
                    if (cancellationToken.IsCancellationRequested || IsDisposed || Disposing) return;
                    header.Detail = enabled ? "On" : "Off";
                    Invalidate();
                });
            }
            catch
            {
                // Panel may already be closed; state enrichment is best-effort.
            }
        }, cancellationToken);
    }

    private static string? ReadWifiSsid(CancellationToken cancellationToken = default)
    {
        try
        {
            var output = RunHidden("netsh", "wlan show interfaces", 2500, cancellationToken);
            string? ssid = null;
            var connected = false;
            foreach (var rawLine in output.Split('\n'))
            {
                var line = rawLine.Trim();
                if (line.StartsWith("State", StringComparison.OrdinalIgnoreCase) && line.Contains("connected", StringComparison.OrdinalIgnoreCase) && !line.Contains("disconnected", StringComparison.OrdinalIgnoreCase))
                {
                    connected = true;
                }

                if (ssid is null && line.StartsWith("SSID", StringComparison.OrdinalIgnoreCase) && !line.StartsWith("BSSID", StringComparison.OrdinalIgnoreCase))
                {
                    var idx = line.IndexOf(':');
                    if (idx > 0) ssid = line[(idx + 1)..].Trim();
                }
            }

            return connected && !string.IsNullOrWhiteSpace(ssid) ? ssid : null;
        }
        catch
        {
            return null;
        }
    }

    private static IEnumerable<string> ReadWifiNetworks(CancellationToken cancellationToken = default)
    {
        var networks = new List<string>();
        try
        {
            var output = RunHidden("netsh", "wlan show networks mode=bssid", 4000, cancellationToken);
            foreach (var rawLine in output.Split('\n'))
            {
                var line = rawLine.Trim();
                if (!line.StartsWith("SSID ", StringComparison.OrdinalIgnoreCase) ||
                    line.StartsWith("BSSID", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var idx = line.IndexOf(':');
                if (idx <= 0) continue;

                var ssid = line[(idx + 1)..].Trim();
                if (!string.IsNullOrWhiteSpace(ssid))
                {
                    networks.Add(ssid);
                }
            }
        }
        catch (Exception ex)
        {
            Program.Log("ReadWifiNetworks failed: " + ex.Message);
        }

        return networks;
    }

    internal static string SanitizeWifiProfileName(string ssid) =>
        string.Concat(ssid.Where(ch => ch != '"' && !char.IsControl(ch))).Trim();

    private static void ConnectWifiProfileAsync(string ssid)
    {
        _ = Task.Run(() =>
        {
            try
            {
                var safeName = SanitizeWifiProfileName(ssid);
                if (string.IsNullOrWhiteSpace(safeName)) return;
                var (exitCode, output) = RunHiddenWithResult("netsh", ["wlan", "connect", $"name={safeName}"], 7000);
                if (exitCode != 0)
                {
                    Program.Log($"Wi-Fi connect failed for '{safeName}' (exit {exitCode}): {output.Trim()}");
                }
            }
            catch (Exception ex)
            {
                Program.Log("Wi-Fi connect failed: " + ex.Message);
            }
        });
    }

    private static bool ReadBluetoothOn(CancellationToken cancellationToken = default)
    {
        try
        {
            var output = RunHidden("sc.exe", "query bthserv", 1200, cancellationToken);
            return output.Contains("RUNNING", StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    private static int? ReadBrightnessPercent(CancellationToken cancellationToken = default) =>
        WmiBrightness.ReadPercent(cancellationToken);

    internal static bool TryReadWmiBrightnessSafely()
    {
        try
        {
            var percent = ReadBrightnessPercent();
            return percent is null || percent is >= 0 and <= 100;
        }
        catch
        {
            return false;
        }
    }

    private static void SetBrightnessAsync(int percent)
    {
        _ = BrightnessWrites.Enqueue(percent);
    }

    private static string RunHidden(
        string fileName,
        string arguments,
        int timeoutMs,
        CancellationToken cancellationToken = default) =>
        RunHiddenCore(new ProcessStartInfo(fileName, arguments), timeoutMs, cancellationToken).Output;

    private static (int ExitCode, string Output) RunHiddenWithResult(
        string fileName,
        IReadOnlyList<string> arguments,
        int timeoutMs,
        CancellationToken cancellationToken = default)
    {
        var psi = new ProcessStartInfo(fileName);
        foreach (var argument in arguments) psi.ArgumentList.Add(argument);
        return RunHiddenCore(psi, timeoutMs, cancellationToken);
    }

    private static (int ExitCode, string Output) RunHiddenCore(
        ProcessStartInfo psi,
        int timeoutMs,
        CancellationToken cancellationToken = default)
    {
        psi.UseShellExecute = false;
        psi.CreateNoWindow = true;
        psi.RedirectStandardOutput = true;
        psi.RedirectStandardError = true;
        using var process = Process.Start(psi);
        if (process is null) return (-1, string.Empty);
        var outputTask = process.StandardOutput.ReadToEndAsync();
        var errorTask = process.StandardError.ReadToEndAsync();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(timeoutMs);

        try
        {
            process.WaitForExitAsync(timeout.Token).GetAwaiter().GetResult();
            var output = outputTask.GetAwaiter().GetResult();
            var error = errorTask.GetAwaiter().GetResult();
            return (process.ExitCode, string.IsNullOrWhiteSpace(output) ? error : output);
        }
        catch (OperationCanceledException)
        {
            try
            {
                if (!process.HasExited)
                {
                    process.Kill(entireProcessTree: true);
                    process.WaitForExit(1000);
                }
            }
            catch
            {
                // The best-effort probe may already have exited.
            }

            return (-1, string.Empty);
        }
    }

    private static string FriendlyUserName()
    {
        var name = Environment.UserName;
        if (string.IsNullOrWhiteSpace(name)) return "User";

        var displayName = new StringBuilder(name.Length + 4);
        for (var index = 0; index < name.Length; index++)
        {
            var current = name[index];
            var startsWord = index > 0
                && char.IsUpper(current)
                && (char.IsLower(name[index - 1])
                    || (index + 1 < name.Length && char.IsLower(name[index + 1])));
            if (startsWord) displayName.Append(' ');
            displayName.Append(current);
        }

        return displayName.ToString();
    }

    private MenuRow AddHeader(string title, string detail)
    {
        var row = new MenuRow(MenuRowKind.Header, title, detail, string.Empty, null, 54);
        _rows.Add(row);
        return row;
    }

    private void AddCard(string label, string detail, Action action)
    {
        _rows.Add(new MenuRow(MenuRowKind.Card, label, detail, string.Empty, action, 52));
    }

    private MenuRow AddItem(string label, Action? action, string shortcut = "")
    {
        var row = new MenuRow(MenuRowKind.Item, label, string.Empty, shortcut, action, 30);
        _rows.Add(row);
        return row;
    }

    private MenuRow AddIconCard(string glyph, string label, string detail, bool active, Action action)
    {
        var row = new MenuRow(MenuRowKind.IconCard, label, detail, string.Empty, action, 50)
        {
            Glyph = glyph,
            Active = active
        };
        _rows.Add(row);
        return row;
    }

    private MenuRow AddSlider(string label, SliderInfo slider)
    {
        var row = new MenuRow(MenuRowKind.Slider, label, string.Empty, string.Empty, null, 56)
        {
            Slider = slider
        };
        _rows.Add(row);
        return row;
    }

    private void AddSeparator()
    {
        _rows.Add(new MenuRow(MenuRowKind.Separator, string.Empty, string.Empty, string.Empty, null, 11));
    }

    private void FitHeight()
    {
        ClientSize = new Size(Width, _rows.Where(row => row.Visible).Sum(row => LogicalToDeviceUnits(row.Height)) + Padding.Vertical);
    }

    private int HitTest(Point point)
    {
        var y = Padding.Top;
        for (var i = 0; i < _rows.Count; i++)
        {
            var row = _rows[i];
            if (!row.Visible) continue;
            var height = LogicalToDeviceUnits(row.Height);
            var rect = new Rectangle(Padding.Left, y, ClientSize.Width - Padding.Horizontal, height);
            if (rect.Contains(point)) return i;
            y += height;
        }

        return -1;
    }

    private void DrawHeader(Graphics graphics, Rectangle rect, MenuRow row)
    {
        var titleRect = new Rectangle(rect.Left + LogicalToDeviceUnits(10), rect.Top + LogicalToDeviceUnits(5), rect.Width - LogicalToDeviceUnits(20), LogicalToDeviceUnits(24));
        var detailRect = new Rectangle(rect.Left + LogicalToDeviceUnits(10), rect.Top + LogicalToDeviceUnits(28), rect.Width - LogicalToDeviceUnits(20), LogicalToDeviceUnits(20));
        TextRenderer.DrawText(graphics, row.Label, _boldFont, titleRect, _primaryText, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
        TextRenderer.DrawText(graphics, row.Detail, _smallFont, detailRect, _secondaryText, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
    }

    private void DrawCard(Graphics graphics, Rectangle rect, MenuRow row, bool hovered)
    {
        var cardRect = Rectangle.Inflate(rect, -LogicalToDeviceUnits(2), -LogicalToDeviceUnits(3));
        using (var path = RoundedRect(cardRect, LogicalToDeviceUnits(8)))
        {
            using var brush = new SolidBrush(hovered ? _cardHover : _card);
            graphics.FillPath(brush, path);
            using var pen = new Pen(Color.FromArgb(hovered ? 58 : 40, 210, 216, 224));
            graphics.DrawPath(pen, path);
        }

        var titleRect = new Rectangle(cardRect.Left + LogicalToDeviceUnits(12), cardRect.Top + LogicalToDeviceUnits(6), cardRect.Width - LogicalToDeviceUnits(24), LogicalToDeviceUnits(20));
        var detailRect = new Rectangle(cardRect.Left + LogicalToDeviceUnits(12), cardRect.Top + LogicalToDeviceUnits(26), cardRect.Width - LogicalToDeviceUnits(24), LogicalToDeviceUnits(18));
        TextRenderer.DrawText(graphics, row.Label, _smallBoldFont, titleRect, _primaryText, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
        TextRenderer.DrawText(graphics, row.Detail, _smallFont, detailRect, _secondaryText, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
    }

    private void DrawIconCard(Graphics graphics, Rectangle rect, MenuRow row, bool hovered)
    {
        var cardRect = Rectangle.Inflate(rect, -LogicalToDeviceUnits(2), -LogicalToDeviceUnits(3));
        using (var path = RoundedRect(cardRect, LogicalToDeviceUnits(12)))
        {
            using var brush = new SolidBrush(hovered ? _cardHover : _card);
            graphics.FillPath(brush, path);
            using var pen = new Pen(Color.FromArgb(hovered ? 58 : 40, 210, 216, 224));
            graphics.DrawPath(pen, path);
        }

        // Circular icon chip: a muted slate tint distinguishes an active feature.
        var chipSize = LogicalToDeviceUnits(30);
        var chipRect = new Rectangle(
            cardRect.Left + LogicalToDeviceUnits(10),
            cardRect.Top + (cardRect.Height - chipSize) / 2,
            chipSize,
            chipSize);
        using (var chipBrush = new SolidBrush(row.Active ? Color.FromArgb(73, 99, 132) : Color.FromArgb(77, 84, 94)))
        {
            graphics.FillEllipse(chipBrush, chipRect);
        }
        using (var chipPen = new Pen(Color.FromArgb(44, 210, 216, 224)))
        {
            graphics.DrawEllipse(chipPen, chipRect);
        }

        TextRenderer.DrawText(graphics, row.Glyph, _iconFont, chipRect, Color.White, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding);

        var textLeft = chipRect.Right + LogicalToDeviceUnits(10);
        var titleRect = new Rectangle(textLeft, cardRect.Top + LogicalToDeviceUnits(5), cardRect.Right - textLeft - LogicalToDeviceUnits(10), LogicalToDeviceUnits(18));
        var detailRect = new Rectangle(textLeft, cardRect.Top + LogicalToDeviceUnits(23), cardRect.Right - textLeft - LogicalToDeviceUnits(10), LogicalToDeviceUnits(16));
        TextRenderer.DrawText(graphics, row.Label, _smallBoldFont, titleRect, _primaryText, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
        TextRenderer.DrawText(graphics, row.Detail, _smallFont, detailRect, _secondaryText, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
    }

    // macOS-style thick pill slider: label above, full-width track with the icon riding
    // the filled end and a round knob at the value position.
    private void DrawSlider(Graphics graphics, Rectangle rect, MenuRow row)
    {
        if (row.Slider is not { } slider) return;

        var labelLeft = rect.Left + LogicalToDeviceUnits(12);
        var valueWidth = LogicalToDeviceUnits(42);
        var labelRect = new Rectangle(
            labelLeft,
            rect.Top + LogicalToDeviceUnits(2),
            Math.Max(0, rect.Right - labelLeft - LogicalToDeviceUnits(12) - valueWidth - LogicalToDeviceUnits(8)),
            LogicalToDeviceUnits(18));
        TextRenderer.DrawText(graphics, row.Label, _smallBoldFont, labelRect, _primaryText, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
        var valueRect = new Rectangle(
            rect.Right - LogicalToDeviceUnits(12) - valueWidth,
            labelRect.Top,
            valueWidth,
            labelRect.Height);
        TextRenderer.DrawText(
            graphics,
            FormatSliderValue(slider.Value),
            _smallFont,
            valueRect,
            _secondaryText,
            TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);

        var track = SliderTrackRect(rect);
        using (var backBrush = new SolidBrush(Color.FromArgb(68, 76, 86)))
        using (var backPath = RoundedRect(track, track.Height / 2))
        {
            graphics.FillPath(backBrush, backPath);
            using var trackPen = new Pen(Color.FromArgb(35, 210, 216, 224));
            graphics.DrawPath(trackPen, backPath);
        }

        var knobRadius = track.Height / 2;
        var usable = track.Width - track.Height;
        var knobCx = track.Left + knobRadius + (int)(Math.Clamp(slider.Value, 0f, 1f) * usable);
        var filled = new Rectangle(track.Left, track.Top, knobCx + knobRadius - track.Left, track.Height);
        using (var fillBrush = new SolidBrush(Color.FromArgb(177, 191, 208)))
        using (var fillPath = RoundedRect(filled, track.Height / 2))
        {
            graphics.FillPath(fillBrush, fillPath);
        }

        var glyphRect = new Rectangle(track.Left, track.Top, track.Height, track.Height);
        TextRenderer.DrawText(graphics, slider.Glyph, _iconFont, glyphRect, Color.FromArgb(40, 45, 52), TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding);

        var knobRect = new Rectangle(knobCx - knobRadius, track.Top, track.Height, track.Height);
        using var knobBrush = new SolidBrush(Color.FromArgb(232, 236, 241));
        graphics.FillEllipse(knobBrush, knobRect);
        using var knobPen = new Pen(Color.FromArgb(72, 20, 23, 28));
        graphics.DrawEllipse(knobPen, knobRect);
    }

    internal static string FormatSliderValue(float value) =>
        $"{Math.Round(Math.Clamp(value, 0F, 1F) * 100F).ToString(System.Globalization.CultureInfo.InvariantCulture)}%";

    private Rectangle SliderTrackRect(Rectangle rowRect)
    {
        var height = LogicalToDeviceUnits(22);
        return new Rectangle(
            rowRect.Left + LogicalToDeviceUnits(12),
            rowRect.Bottom - height - LogicalToDeviceUnits(6),
            rowRect.Width - LogicalToDeviceUnits(24),
            height);
    }

    private Rectangle RowRect(int index)
    {
        var y = Padding.Top;
        for (var i = 0; i < index; i++)
        {
            y += LogicalToDeviceUnits(_rows[i].Height);
        }

        return new Rectangle(Padding.Left, y, ClientSize.Width - Padding.Horizontal, LogicalToDeviceUnits(_rows[index].Height));
    }

    private void UpdateSliderFromX(int rowIndex, int x, bool commit)
    {
        if (_rows[rowIndex].Slider is not { } slider) return;

        var track = SliderTrackRect(RowRect(rowIndex));
        var usable = Math.Max(1, track.Width - track.Height);
        var value = Math.Clamp((x - track.Left - (track.Height / 2f)) / usable, 0f, 1f);
        slider.SetUserValue(value);
        Invalidate();
        slider.OnChange?.Invoke(value);
        if (commit)
        {
            slider.OnCommit?.Invoke(value);
        }
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button != MouseButtons.Left) return;

        var hit = HitTest(e.Location);
        if (hit >= 0 && _rows[hit].Kind == MenuRowKind.Slider)
        {
            _dragRow = hit;
            Capture = true;
            UpdateSliderFromX(hit, e.X, commit: false);
        }
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (_dragRow < 0) return;

        UpdateSliderFromX(_dragRow, e.X, commit: true);
        _dragRow = -1;
        Capture = false;
    }

    protected override void OnMouseCaptureChanged(EventArgs e)
    {
        base.OnMouseCaptureChanged(e);
        if (!Capture) _dragRow = -1;
    }

    private void DrawItem(Graphics graphics, Rectangle rect, MenuRow row, bool hovered)
    {
        var rowRect = Rectangle.Inflate(rect, -LogicalToDeviceUnits(2), -LogicalToDeviceUnits(2));
        if (hovered && row.Action is not null)
        {
            using var brush = new SolidBrush(_hover);
            using var path = RoundedRect(rowRect, LogicalToDeviceUnits(6));
            graphics.FillPath(brush, path);
        }

        var textRect = new Rectangle(rowRect.Left + LogicalToDeviceUnits(12), rowRect.Top, rowRect.Width - LogicalToDeviceUnits(24), rowRect.Height);
        if (!string.IsNullOrWhiteSpace(row.Shortcut))
        {
            var shortcutWidth = LogicalToDeviceUnits(row.Shortcut == ">" ? 24 : 96);
            var shortcutRect = new Rectangle(rowRect.Right - shortcutWidth - LogicalToDeviceUnits(12), rowRect.Top, shortcutWidth, rowRect.Height);
            textRect.Width -= shortcutWidth + LogicalToDeviceUnits(18);
            TextRenderer.DrawText(graphics, row.Shortcut, _smallFont, shortcutRect, _secondaryText, TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
        }

        TextRenderer.DrawText(graphics, row.Label, _regularFont, textRect, _primaryText, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
    }

    internal static bool OutsideClickSelfTest() =>
        !ShouldCloseOnOutsideClick(false, true, true, false, TimeSpan.FromMilliseconds(200), false) &&
        !ShouldCloseOnOutsideClick(true, false, true, false, TimeSpan.FromMilliseconds(200), false) &&
        !ShouldCloseOnOutsideClick(true, true, true, false, TimeSpan.FromMilliseconds(60), false) &&
        !ShouldCloseOnOutsideClick(true, true, true, false, TimeSpan.FromMilliseconds(120), true) &&
        ShouldCloseOnOutsideClick(true, true, true, false, TimeSpan.FromMilliseconds(120), false);

    internal static bool ShouldCloseOnOutsideClick(
        bool hasShown,
        bool sawLeftButtonUpAfterShow,
        bool leftMouseDown,
        bool wasLeftMouseDown,
        TimeSpan elapsedSinceShown,
        bool cursorInsideBounds)
    {
        if (!hasShown || !sawLeftButtonUpAfterShow || elapsedSinceShown.TotalMilliseconds < 100)
            return false;
        return leftMouseDown && !wasLeftMouseDown && !cursorInsideBounds;
    }

    private void CloseAfterOutsideClick()
    {
        if (!_hasShown) return;

        var leftMouseDown = (Control.MouseButtons & MouseButtons.Left) == MouseButtons.Left;
        if (!leftMouseDown) _sawLeftButtonUpAfterShow = true;
        if (ShouldCloseOnOutsideClick(
                _hasShown,
                _sawLeftButtonUpAfterShow,
                leftMouseDown,
                _wasLeftMouseDown,
                DateTime.UtcNow - _shownAt,
                Bounds.Contains(Cursor.Position)))
        {
            Close();
        }
        _wasLeftMouseDown = leftMouseDown;
    }

    private void CloseIfSystemSwitcherStarts()
    {
        var altPressed = NativeMethods.IsAltPressed();
        var age = DateTime.UtcNow - _shownAt;
        var foreground = NativeMethods.GetForegroundWindowHandle();
        if (ShouldDismissSystemSwitcher(
                altPressed,
                age,
                _foregroundAtShown,
                foreground,
                Handle))
        {
            Program.Log($"Closing {Text}: Alt/system switcher detected");
            Close();
        }
    }

    internal static bool ShouldDismissSystemSwitcher(
        bool altPressed,
        TimeSpan age,
        IntPtr foregroundAtShown,
        IntPtr foreground,
        IntPtr ownHandle)
    {
        // A normal foreground change is not evidence of Alt+Tab. Outside-click
        // dismissal remains owned by CloseAfterOutsideClick; this decision is only
        // for an observed Alt-down/system-switcher transition.
        return altPressed;
    }

    private static GraphicsPath RoundedRect(Rectangle bounds, int radius)
    {
        var diameter = radius * 2;
        var path = new GraphicsPath();
        path.AddArc(bounds.Left, bounds.Top, diameter, diameter, 180, 90);
        path.AddArc(bounds.Right - diameter, bounds.Top, diameter, diameter, 270, 90);
        path.AddArc(bounds.Right - diameter, bounds.Bottom - diameter, diameter, diameter, 0, 90);
        path.AddArc(bounds.Left, bounds.Bottom - diameter, diameter, diameter, 90, 90);
        path.CloseFigure();
        return path;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing && !_managedResourcesDisposed)
        {
            _managedResourcesDisposed = true;
            _lifetimeCts.Cancel();
            _outsideClickTimer.Dispose();
            _systemSwitchTimer.Dispose();
            _regularFont.Dispose();
            _boldFont.Dispose();
            _smallFont.Dispose();
            _smallBoldFont.Dispose();
            _iconFont.Dispose();
            _lifetimeCts.Dispose();
        }

        base.Dispose(disposing);
    }

    private static void Start(string fileName, string arguments = "")
    {
        Process.Start(new ProcessStartInfo(fileName, arguments) { UseShellExecute = true });
    }

    private static bool ShowWarningConfirmation(string title, string message)
    {
        using var owner = new Form
        {
            TopMost = true,
            ShowInTaskbar = false,
            FormBorderStyle = FormBorderStyle.None,
            StartPosition = FormStartPosition.CenterScreen,
            Size = new Size(1, 1),
            Opacity = 0
        };
        owner.Show();
        owner.Activate();
        return MessageBox.Show(owner, message, title, MessageBoxButtons.YesNo, MessageBoxIcon.Warning) == DialogResult.Yes;
    }

    private static void Confirm(string title, string message, string fileName, string arguments)
    {
        if (ShowWarningConfirmation(title, message))
        {
            Start(fileName, arguments);
        }
    }

    internal static bool SleepActionSelfTest()
    {
        var calls = 0;
        var declined = ExecuteConfirmedSleep(
            confirmed: false,
            suspend: () =>
            {
                calls++;
                return true;
            });
        var accepted = ExecuteConfirmedSleep(
            confirmed: true,
            suspend: () =>
            {
                calls++;
                return true;
            });
        return !declined && accepted && calls == 1;
    }

    internal static bool ExecuteConfirmedSleep(bool confirmed, Func<bool> suspend)
    {
        if (!confirmed) return false;
        return suspend();
    }

    private static void ConfirmSleep()
    {
        var confirmed = ShowWarningConfirmation("Sleep", "Put this PC to sleep now?");
        if (!confirmed) return;

        var suspended = ExecuteConfirmedSleep(
            confirmed,
            () => NativeMethods.SetSuspendState(
                hibernate: false,
                forceCritical: false,
                disableWakeEvent: false));
        if (!suspended)
        {
            Program.Log("SetSuspendState returned false; the PC was not suspended.");
        }
    }

    internal static void ToggleDesktop()
    {
        var shellType = Type.GetTypeFromProgID("Shell.Application");
        if (shellType is null) return;
        dynamic? shell = Activator.CreateInstance(shellType);
        if (shell is null) return;

        try
        {
            // Derive the direction from the real desktop rather than a local flag.
            // A flag drifts as soon as the user also invokes Win+D or the taskbar.
            if (NativeMethods.HasVisibleApplicationWindow()) shell.MinimizeAll();
            else shell.UndoMinimizeAll();
        }
        finally
        {
            Marshal.FinalReleaseComObject(shell);
        }
    }

    private static string GetBatterySummary()
    {
        try
        {
            var status = SystemInformation.PowerStatus;
            if (status.BatteryChargeStatus.HasFlag(BatteryChargeStatus.NoSystemBattery)) return "Plugged in";
            var pct = status.BatteryLifePercent < 0
                ? 100
                : Math.Clamp((int)Math.Round(status.BatteryLifePercent * 100), 0, 100);
            var charging = status.PowerLineStatus == PowerLineStatus.Online && pct < 100
                ? " - charging"
                : string.Empty;
            return $"Battery {pct}%{charging}";
        }
        catch
        {
            return "Power status";
        }
    }

    private enum MenuRowKind
    {
        Item,
        Separator,
        Header,
        Card,
        IconCard,
        Slider
    }

    private sealed class MenuRow
    {
        public MenuRow(MenuRowKind kind, string label, string detail, string shortcut, Action? action, int height)
        {
            Kind = kind;
            Label = label;
            Detail = detail;
            Shortcut = shortcut;
            Action = action;
            Height = height;
        }

        public MenuRowKind Kind { get; }

        public string Label { get; set; }

        public string Detail { get; set; }

        public string Shortcut { get; set; }

        public Action? Action { get; set; }

        public int Height { get; }

        public bool Visible { get; set; } = true;

        // IconCard extras: Segoe Fluent icon glyph + accent state (blue chip when active).
        public string Glyph { get; set; } = string.Empty;

        public bool Active { get; set; }

        // Slider extras.
        public SliderInfo? Slider { get; set; }
    }

    internal static bool SliderStateSelfTest()
    {
        var slider = new SliderInfo();
        slider.ApplyInitialValue(0.3f);
        if (slider.Value != 0.3f) return false;
        slider.SetUserValue(0.8f);
        slider.ApplyInitialValue(0.2f);
        return slider.Value == 0.8f;
    }

    private sealed class SliderInfo
    {
        private bool _hasUserValue;

        public string Glyph { get; set; } = string.Empty;

        public float Value { get; set; } = 0.5f;

        public Action<float>? OnChange { get; set; }

        public Action<float>? OnCommit { get; set; }

        public void SetUserValue(float value)
        {
            _hasUserValue = true;
            Value = Math.Clamp(value, 0f, 1f);
        }

        public void ApplyInitialValue(float value)
        {
            if (!_hasUserValue) Value = Math.Clamp(value, 0f, 1f);
        }
    }
}

internal static class NativeMethods
{
    private static readonly IntPtr HwndTop = IntPtr.Zero;
    private static readonly IntPtr HwndTopMost = new(-1);
    private const uint SwpNoMove = 0x0002;
    private const uint SwpNoSize = 0x0001;
    private const uint SwpNoActivate = 0x0010;
    private const uint SwpShowWindow = 0x0040;
    private const int GwlExStyle = -20;
    private const int WsExToolWindow = 0x00000080;
    private const uint GwOwner = 4;
    private const int DwmwaCloaked = 14;

    private delegate bool EnumWindowsProc(IntPtr window, IntPtr parameter);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetWindowPos(
        IntPtr hWnd,
        IntPtr hWndInsertAfter,
        int x,
        int y,
        int cx,
        int cy,
        uint uFlags);

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern bool EnumWindows(EnumWindowsProc callback, IntPtr parameter);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(IntPtr window);

    [DllImport("user32.dll")]
    private static extern bool IsIconic(IntPtr window);

    [DllImport("user32.dll")]
    private static extern IntPtr GetWindow(IntPtr window, uint command);

    [DllImport("user32.dll")]
    private static extern int GetWindowLong(IntPtr window, int index);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr window, out uint processId);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(IntPtr window, StringBuilder className, int maxCount);

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int vKey);

    [DllImport("powrprof.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool SetSuspendState(
        bool hibernate,
        bool forceCritical,
        bool disableWakeEvent);

    [DllImport("user32.dll")]
    private static extern void keybd_event(byte virtualKey, byte scanCode, uint flags, UIntPtr extraInfo);

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    [DllImport("dwmapi.dll")]
    private static extern int DwmGetWindowAttribute(IntPtr hwnd, int attribute, out int value, int size);

    public static void ShowWithoutActivation(Form form)
    {
        // Topmost-while-open is the only reliable way for a NO-ACTIVATE popup to appear
        // above the user's active window: HWND_TOP cannot elevate an inactive window over
        // the foreground one, so panels opened BEHIND the app the user was working in
        // (useless). Taking activation is not an option either - Windows' foreground
        // lock denies focus grabs to a background pipe server. The R-04 "lingering over
        // Alt+Tab" hazard is prevented by DISMISSAL, not z-order: the foreground-change
        // timer and Alt detection close the panel the instant any other window takes
        // focus, so the topmost flag never outlives the popup's few seconds on screen.
        ShowWindow(form.Handle, 8); // SW_SHOWNA: show without taking keyboard focus.
        SetWindowPos(form.Handle, HwndTopMost, 0, 0, 0, 0, SwpNoMove | SwpNoSize | SwpNoActivate | SwpShowWindow);
    }

    internal static bool IsAltKeyDown(short asyncKeyState) =>
        (asyncKeyState & unchecked((short)0x8000)) != 0;

    public static bool IsAltPressed()
    {
        const int vkMenu = 0x12;
        return IsAltKeyDown(GetAsyncKeyState(vkMenu));
    }

    public static void PressAltTab(Action? whilePressed = null)
    {
        const byte vkMenu = 0x12;
        const byte vkTab = 0x09;
        const uint keyUp = 0x0002;
        keybd_event(vkMenu, 0, 0, UIntPtr.Zero);
        try
        {
            keybd_event(vkTab, 0, 0, UIntPtr.Zero);
            Thread.Sleep(80);
            whilePressed?.Invoke();
        }
        finally
        {
            keybd_event(vkTab, 0, keyUp, UIntPtr.Zero);
            keybd_event(vkMenu, 0, keyUp, UIntPtr.Zero);
        }
    }

    public static IntPtr GetForegroundWindowHandle()
    {
        return GetForegroundWindow();
    }

    public static bool HasVisibleApplicationWindow()
    {
        var found = false;
        var ownProcessId = (uint)Environment.ProcessId;
        EnumWindows((window, _) =>
        {
            if (!IsWindowVisible(window) || IsIconic(window)) return true;
            if (GetWindow(window, GwOwner) != IntPtr.Zero) return true;
            if ((GetWindowLong(window, GwlExStyle) & WsExToolWindow) != 0) return true;
            GetWindowThreadProcessId(window, out var processId);
            if (processId == ownProcessId) return true;

            var classBuffer = new StringBuilder(256);
            GetClassName(window, classBuffer, classBuffer.Capacity);
            var windowClass = classBuffer.ToString();
            if (windowClass is "Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd")
            {
                return true;
            }

            if (DwmGetWindowAttribute(window, DwmwaCloaked, out var cloaked, sizeof(int)) == 0 && cloaked != 0)
            {
                return true;
            }

            var processName = string.Empty;
            try
            {
                using var process = Process.GetProcessById((int)processId);
                processName = process.ProcessName;
            }
            catch
            {
                // The window can disappear while Show Desktop is enumerating it.
            }
            if (processName is "ShellExperienceHost" or "StartMenuExperienceHost" or "SearchHost" or "TextInputHost")
            {
                return true;
            }

            Program.Log($"Show Desktop found visible window: {processName} [{windowClass}]");
            found = true;
            return false;
        }, IntPtr.Zero);
        return found;
    }

    // Windows 11 native rounded corners + dark frame for a borderless popup, so the
    // panels read as system surfaces instead of hard rectangles.
    public static void ApplyRoundedDarkChrome(IntPtr handle)
    {
        try
        {
            var dark = 1;
            DwmSetWindowAttribute(handle, 20, ref dark, sizeof(int)); // DWMWA_USE_IMMERSIVE_DARK_MODE
            var corner = 2;
            DwmSetWindowAttribute(handle, 33, ref corner, sizeof(int)); // DWMWA_WINDOW_CORNER_PREFERENCE = ROUND
            var border = 0x00463F3A; // subtle dark border (COLORREF, BGR)
            DwmSetWindowAttribute(handle, 34, ref border, sizeof(int)); // DWMWA_BORDER_COLOR
        }
        catch
        {
            // Cosmetic only; never let chrome styling break the menu.
        }
    }
}

// Master-volume control delegates to shared Core Audio endpoint helper.
internal static class VolumeService
{
    public static float? GetMasterVolume() => MacMakeover.Shell.CoreAudioVolume.GetMasterVolume(Program.Log);

    public static void SetMasterVolume(float level) => MacMakeover.Shell.CoreAudioVolume.SetMasterVolume(level, Program.Log);
}
