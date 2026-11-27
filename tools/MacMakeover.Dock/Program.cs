using MacMakeover.Shell;
using Microsoft.Win32;
using System.Diagnostics;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;

namespace MacMakeover.Dock;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        if (args.Any(value =>
                value.Equals("--activation-test", StringComparison.OrdinalIgnoreCase) ||
                value.Equals("--activation-window-test", StringComparison.OrdinalIgnoreCase) ||
                value.Equals("--activation-window-test-interactive", StringComparison.OrdinalIgnoreCase) ||
                value.Equals("--responsiveness-test", StringComparison.OrdinalIgnoreCase) ||
                value.Equals("--mode-test", StringComparison.OrdinalIgnoreCase) ||
                value.Equals("--quit-test", StringComparison.OrdinalIgnoreCase) ||
                value.Equals("--lifecycle-test", StringComparison.OrdinalIgnoreCase) ||
                value.Equals("--regression-test", StringComparison.OrdinalIgnoreCase) ||
                value.Equals("--self-test", StringComparison.OrdinalIgnoreCase) ||
                value.Equals("--snapshot-running", StringComparison.OrdinalIgnoreCase) ||
                value.Equals("--export-icons", StringComparison.OrdinalIgnoreCase) ||
                value.StartsWith("--probe-window", StringComparison.OrdinalIgnoreCase) ||
                value.StartsWith("--activation-", StringComparison.OrdinalIgnoreCase) ||
                value.StartsWith("--quit-probe", StringComparison.OrdinalIgnoreCase)))
        {
            RollingLog.SuppressForProcess();
        }
        if (AppWindowActivationTests.TryRunProbe(args)) return;
        if (args.Contains("--activation-test", StringComparer.OrdinalIgnoreCase) ||
            args.Contains("--activation-window-test", StringComparer.OrdinalIgnoreCase) ||
            args.Contains("--activation-window-test-interactive", StringComparer.OrdinalIgnoreCase))
        {
            ApplicationConfiguration.Initialize();
            Environment.ExitCode = args.Contains("--activation-test", StringComparer.OrdinalIgnoreCase)
                ? AppWindowActivationTests.Run()
                : AppWindowActivationTests.RunWindowTests(args.Contains("--activation-window-test-interactive", StringComparer.OrdinalIgnoreCase));
            return;
        }
        if (args.Contains("--responsiveness-test", StringComparer.OrdinalIgnoreCase))
        {
            ApplicationConfiguration.Initialize();
            Environment.ExitCode = DockResponsivenessTests.Run();
            return;
        }
        if (DockModeCommands.TryRun(args)) return;
        if (AppQuitTests.TryRunProbe(args)) return;
        if (args.Any(value => value.Equals("--quit-test", StringComparison.OrdinalIgnoreCase)))
        {
            ApplicationConfiguration.Initialize();
            Environment.ExitCode = AppQuitTests.Run();
            return;
        }
        if (args.Any(value => value.Equals("--lifecycle-test", StringComparison.OrdinalIgnoreCase)))
        {
            ApplicationConfiguration.Initialize();
            Environment.ExitCode = DockLifecycleTests.Run();
            return;
        }
        var hungProbeWindowArgument = Array.FindIndex(
            args,
            value => value.Equals("--probe-window-hung", StringComparison.OrdinalIgnoreCase));
        if (hungProbeWindowArgument >= 0)
        {
            var probeTitle = hungProbeWindowArgument + 1 < args.Length
                ? args[hungProbeWindowArgument + 1]
                : "MacMakeover Hung Icon Probe";
            ApplicationConfiguration.Initialize();
            using var probeIcon = (Icon)SystemIcons.Application.Clone();
            using var probe = new HungIconProbeForm
            {
                Text = probeTitle,
                StartPosition = FormStartPosition.Manual,
                Location = new Point(-30000, -30000),
                Size = new Size(320, 180),
                Icon = probeIcon,
                ShowInTaskbar = true
            };
            Application.Run(probe);
            return;
        }
        var probeWindowArgument = Array.FindIndex(
            args,
            value => value.Equals("--probe-window", StringComparison.OrdinalIgnoreCase));
        if (probeWindowArgument >= 0)
        {
            var probeTitle = probeWindowArgument + 1 < args.Length
                ? args[probeWindowArgument + 1]
                : "MacMakeover Dynamic Dock Probe";
            ApplicationConfiguration.Initialize();
            using var probeIcon = (Icon)SystemIcons.Application.Clone();
            using var probe = new Form
            {
                Text = probeTitle,
                StartPosition = FormStartPosition.Manual,
                Location = new Point(-30000, -30000),
                Size = new Size(320, 180),
                Icon = probeIcon,
                ShowInTaskbar = true
            };
            Application.Run(probe);
            return;
        }
        if (args.Any(value => value.Equals("--regression-test", StringComparison.OrdinalIgnoreCase)))
        {
            ApplicationConfiguration.Initialize();
            Environment.ExitCode = DockRegressionTests.Run();
            return;
        }
        var preview = args.Any(value => value.Equals("--preview", StringComparison.OrdinalIgnoreCase));
        var previewAll = args.Any(value => value.Equals("--preview-all", StringComparison.OrdinalIgnoreCase));
        if (args.Length >= 2 && args[0].Equals("--export-icons", StringComparison.OrdinalIgnoreCase))
        {
            ExportIcons(args[1]);
            return;
        }
        if (args.Length >= 2 && args[0].Equals("--snapshot-running", StringComparison.OrdinalIgnoreCase))
        {
            ApplicationConfiguration.Initialize();
            var pinned = PinnedApp.Load();
            var snapshot = RunningAppSnapshot.Capture(pinned).Select(app => new
            {
                app.Key,
                app.Name,
                app.ProcessName,
                app.ExecutablePath,
                Windows = app.Windows.Select(window => window.ToInt64()).ToArray()
            });
            File.WriteAllText(args[1], JsonSerializer.Serialize(snapshot, new JsonSerializerOptions { WriteIndented = true }));
            return;
        }
        if (args.Any(value => value.Equals("--self-test", StringComparison.OrdinalIgnoreCase)))
        {
            try
            {
                var apps = PinnedApp.Load();
                if (apps.Count == 0) { Environment.ExitCode = 2; return; }
                foreach (var app in apps)
                {
                    using var icon = app.LoadIcon(56);
                    if (icon is null) { Environment.ExitCode = 3; return; }
                }
                _ = RunningAppSnapshot.Capture(apps);
                Environment.ExitCode = 0;
            }
            catch { Environment.ExitCode = 4; }
            return;
        }
        if (args.Any(value => value.Equals("--shutdown", StringComparison.OrdinalIgnoreCase)))
        {
            var eventName = preview ? "Local\\MacMakeover.Dock.Preview.Exit" : "Local\\MacMakeover.Dock.Exit";
            try { EventWaitHandle.OpenExisting(eventName).Set(); } catch (WaitHandleCannotBeOpenedException) { }
            return;
        }
        var previewHover = args.Any(value => value.Equals("--preview-hover", StringComparison.OrdinalIgnoreCase));
        using var mutex = new Mutex(true, preview ? "Local\\MacMakeover.Dock.Preview" : "Local\\MacMakeover.Dock", out var first);
        if (!first) return;
        using var exit = new EventWaitHandle(false, EventResetMode.AutoReset, preview ? "Local\\MacMakeover.Dock.Preview.Exit" : "Local\\MacMakeover.Dock.Exit");
        ApplicationConfiguration.Initialize();
        Application.Run(new DockContext(preview, previewAll, previewHover, exit));
    }

    private static void ExportIcons(string directory)
    {
        Directory.CreateDirectory(directory);
        foreach (var app in PinnedApp.Load())
        {
            using var icon = app.LoadIcon(84);
            if (icon is null) continue;
            var fileName = string.Concat(app.Name.Select(character =>
                Path.GetInvalidFileNameChars().Contains(character) ? '_' : character));
            icon.Save(Path.Combine(directory, fileName + ".png"), ImageFormat.Png);
        }
    }
}

internal sealed class HungIconProbeForm : Form
{
    protected override void WndProc(ref Message message)
    {
        if (message.Msg == NativeMethods.WmGetIcon)
        {
            Thread.Sleep(2000);
        }
        base.WndProc(ref message);
    }
}

internal static class DockRegressionTests
{
    public static int Run()
    {
        // A prior run can still be releasing its probe image when the next run
        // starts. A per-run filename keeps repeated headless runs independent.
        var probePath = Path.Combine(
            AppContext.BaseDirectory,
            $"MacMakeover.QaProbe-{Guid.NewGuid():N}.exe");
        var pinStatePath = Path.Combine(Path.GetTempPath(), "MacMakeover", $"dock-pins-qa-{Environment.ProcessId}.json");
        try
        {
            Environment.SetEnvironmentVariable("MACMAKEOVER_DOCK_PIN_STATE", pinStatePath);
            File.Copy(Environment.ProcessPath!, probePath, true);
            if (!TestAppBarGeometryHelpers()) return 5;
            if (!TestAppBarRecoveryPolicy()) return 6;
            if (!TestDockWindowTitle()) return 7;
            if (!TestFileExplorerActivationPolicy()) return 8;
            if (!TestStaleSystemPinPolicy()) return 9;
            if (!TestDockPointerInput()) return 17;
            if (!DockHoverAnimationTests.Run()) return 18;
            if (DockLifecycleTests.Run() != 0) return 19;
            if (AppQuitTests.Run() != 0) return 20;
            if (!TestPackagedPinIdentity()) return 16;
            if (!TestDisplayRebuildPolicy()) return 10;
            if (!TestExecutableIdentityMatching()) return 11;
            if (!TestDockStateCaptureCache()) return 12;
            if (!TestOverrideIconNormalization()) return 13;
            if (!TestRunningAppIconFallback(probePath)) return 14;
            if (!TestHungIconLookup(probePath)) return 15;
            if (!TestDynamicApp(probePath)) return 2;
            if (!TestPinnedApp(probePath)) return 3;
            return 0;
        }
        catch (Exception exception)
        {
            Console.Error.WriteLine(exception);
            return 1;
        }
        finally
        {
            DeleteBestEffort(probePath);
            DeleteBestEffort(pinStatePath);
        }
    }

    private static void DeleteBestEffort(string path)
    {
        for (var attempt = 0; attempt < 20; attempt++)
        {
            try
            {
                File.Delete(path);
                return;
            }
            catch (IOException)
            {
                Thread.Sleep(25);
            }
            catch (UnauthorizedAccessException)
            {
                return;
            }
        }
    }

    private static bool TestExecutableIdentityMatching()
    {
        var chromePath = Path.Combine(Path.GetTempPath(), "MacMakeover", "Google Chrome", "Application", "chrome.exe");
        var browserClawPath = Path.Combine(Path.GetTempPath(), "MacMakeover", "BrowserClaw", "Application", "chrome.exe");
        var chromePin = new PinnedApp
        {
            Name = "Google Chrome",
            Patterns = [],
            ExecutablePath = chromePath,
            ProcessNames = ["chrome"]
        };
        var browserClawPin = new PinnedApp
        {
            Name = "BrowserClaw",
            Patterns = [],
            ExecutablePath = browserClawPath,
            ProcessNames = ["chrome"]
        };
        var chromeProcess = new ProcessIdentity("chrome", chromePath.ToUpperInvariant());
        var browserClawProcess = new ProcessIdentity("chrome", browserClawPath);

        // Same basename + same normalized path is a match, while a different path is not.
        if (!chromePin.MatchesProcess(chromeProcess.ProcessName, chromeProcess.ExecutablePath)) return false;
        if (chromePin.MatchesProcess(browserClawProcess.ProcessName, browserClawProcess.ExecutablePath)) return false;
        if (!browserClawPin.MatchesProcess(browserClawProcess.ProcessName, browserClawProcess.ExecutablePath)) return false;
        if (!chromePin.IsRunning(new[] { chromeProcess })) return false;
        if (chromePin.IsRunning(new[] { browserClawProcess })) return false;
        if (!browserClawPin.IsRunning(new[] { browserClawProcess })) return false;

        if (!RunningAppSnapshot.IsPinnedProcess(new[] { chromePin }, "chrome", chromePath)) return false;
        if (RunningAppSnapshot.IsPinnedProcess(new[] { chromePin }, "chrome", browserClawPath)) return false;

        // If the candidate path is unavailable, retain the existing process-name fallback.
        return chromePin.MatchesProcess("chrome", null);
    }

    private static bool TestDynamicApp(string probePath)
    {
        using var probe = StartProbe(probePath, "MacMakeover Dock Probe One");
        using var secondProbe = StartProbe(probePath, "MacMakeover Dock Probe Two");
        var snapshot = WaitForSnapshot(probe, expectedWindows: 2);
        if (snapshot is null) return false;

        using var item = new DockItem(snapshot, 28);
        using var menu = DockForm.BuildContextMenu(item);
        if (!HasCommands(menu, "Open", "Pin to Dock", "Close All Windows")) return false;
        var windowEntries = WindowEntries(menu);
        if (windowEntries.Count != 2 ||
            !windowEntries.Any(entry => entry.ToolTipText == "MacMakeover Dock Probe One") ||
            !windowEntries.Any(entry => entry.ToolTipText == "MacMakeover Dock Probe Two")) return false;
        if (item.IsPinned || !item.CanPin || !item.CanClose) return false;
        if (!TestContextMenuLifetime(item)) return false;

        menu.Items.Cast<ToolStripItem>().First(entry => entry.Text == "Pin to Dock").PerformClick();
        var persisted = PinnedApp.Load()
            .FirstOrDefault(app => app.MatchesProcess(snapshot.ProcessName));
        if (persisted is null || !persisted.IsUserPin) return false;
        using (var persistedItem = new DockItem(persisted, 28))
        using (var persistedMenu = DockForm.BuildContextMenu(persistedItem))
        {
            if (!HasCommands(persistedMenu, "Open", "Remove from Dock", "Close All Windows")) return false;
            persistedMenu.Items.Cast<ToolStripItem>().First(entry => entry.Text == "Remove from Dock").PerformClick();
        }
        if (PinnedApp.Load().Any(app => app.MatchesProcess(snapshot.ProcessName))) return false;

        secondProbe.Refresh();
        var secondWindow = secondProbe.MainWindowHandle;
        NativeMethods.ShowWindow(secondWindow, NativeMethods.SwMinimize);
        if (!WaitUntil(() => NativeMethods.IsIconic(secondWindow), TimeSpan.FromSeconds(2))) return false;
        var secondEntry = windowEntries.Single(entry => entry.ToolTipText == "MacMakeover Dock Probe Two");
        secondEntry.PerformClick();
        if (!WaitUntil(() => !NativeMethods.IsIconic(secondWindow), TimeSpan.FromSeconds(2))) return false;
        menu.Items.Cast<ToolStripItem>().First(entry => entry.Text == "Close All Windows").PerformClick();
        return probe.WaitForExit(3000) && secondProbe.WaitForExit(3000);
    }

    private static bool TestContextMenuLifetime(DockItem item)
    {
        using var owner = new Form
        {
            ShowInTaskbar = false,
            StartPosition = FormStartPosition.Manual,
            Location = new Point(-30000, -30000),
            Size = new Size(10, 10)
        };
        owner.Show();

        Exception? threadException = null;
        ThreadExceptionEventHandler handler = (_, args) => threadException = args.Exception;
        Application.ThreadException += handler;
        try
        {
            var menu = DockForm.BuildContextMenu(item);
            var outsideClickMonitor = DockForm.DisposeAfterClose(owner, menu);
            menu.Show(owner, Point.Empty);
            var outsidePoint = new Point(menu.Right + 1, menu.Bottom + 1);
            if (!outsideClickMonitor.IsActive ||
                !ContextMenuOutsideClickMonitor.IsOutside(menu.Bounds, outsidePoint) ||
                ContextMenuOutsideClickMonitor.IsOutside(menu.Bounds, menu.Bounds.Location))
            {
                menu.Dispose();
                return false;
            }
            outsideClickMonitor.DismissAt(outsidePoint);
            var disposed = WaitUntil(() => menu.IsDisposed, TimeSpan.FromSeconds(2));
            if (!disposed) menu.Dispose();
            if (!disposed || threadException is not null) return false;

            using var openMenu = DockForm.BuildContextMenu(item);
            using var openMonitor = DockForm.DisposeAfterClose(owner, openMenu);
            openMenu.Show(owner, Point.Empty);
            if (!openMonitor.IsActive) return false;
            owner.Dispose();
            return openMenu.IsDisposed && !openMonitor.IsActive && threadException is null;
        }
        finally
        {
            Application.ThreadException -= handler;
        }
    }

    private static bool TestPinnedApp(string probePath)
    {
        using var probe = StartProbe(probePath);
        var snapshot = WaitForSnapshot(probe);
        if (snapshot is null) return false;

        var pinned = new PinnedApp
        {
            Name = "MacMakeover QA Probe",
            Patterns = [],
            ExecutablePath = probePath,
            ProcessNames = [snapshot.ProcessName],
            IsUserPin = true
        };
        using var item = new DockItem(pinned, 28);
        using var menu = DockForm.BuildContextMenu(item);
        if (!HasCommands(menu, "Open", "Remove from Dock", "Close All Windows")) return false;
        if (WindowEntries(menu).Count != 1) return false;
        if (!item.IsPinned || item.CanPin || !item.CanClose) return false;

        NativeMethods.ShowWindow(snapshot.Windows[0], NativeMethods.SwMinimize);
        if (!WaitUntil(() => NativeMethods.IsIconic(snapshot.Windows[0]), TimeSpan.FromSeconds(2))) return false;
        menu.Items.Cast<ToolStripItem>().First(entry => entry.Text == "Open").PerformClick();
        if (!WaitUntil(() => !NativeMethods.IsIconic(snapshot.Windows[0]), TimeSpan.FromSeconds(2))) return false;
        menu.Items.Cast<ToolStripItem>().First(entry => entry.Text == "Close All Windows").PerformClick();
        return probe.WaitForExit(3000);
    }

    private static Process StartProbe(string probePath, string? title = null)
    {
        var startInfo = new ProcessStartInfo(probePath)
        {
            UseShellExecute = false
        };
        startInfo.ArgumentList.Add("--probe-window");
        if (!string.IsNullOrWhiteSpace(title)) startInfo.ArgumentList.Add(title);
        var process = Process.Start(startInfo) ??
                      throw new InvalidOperationException("Could not start Dock QA probe.");
        if (!WaitUntil(() =>
            {
                process.Refresh();
                return process.HasExited || process.MainWindowHandle != IntPtr.Zero;
            }, TimeSpan.FromSeconds(5)) || process.HasExited)
        {
            process.Dispose();
            throw new InvalidOperationException("Dock QA probe did not expose a window.");
        }
        return process;
    }

    private static Process StartHungProbe(string probePath)
    {
        var startInfo = new ProcessStartInfo(probePath)
        {
            UseShellExecute = false
        };
        startInfo.ArgumentList.Add("--probe-window-hung");
        var process = Process.Start(startInfo) ??
                      throw new InvalidOperationException("Could not start Dock hung-icon probe.");
        if (!WaitUntil(() =>
            {
                process.Refresh();
                return process.HasExited || process.MainWindowHandle != IntPtr.Zero;
            }, TimeSpan.FromSeconds(5)) || process.HasExited)
        {
            try
            {
                if (!process.HasExited) process.Kill(entireProcessTree: true);
            }
            catch (InvalidOperationException) { }
            catch (System.ComponentModel.Win32Exception) { }
            process.Dispose();
            throw new InvalidOperationException("Dock hung-icon probe did not expose a window.");
        }
        return process;
    }

    private static RunningAppSnapshot? WaitForSnapshot(Process process, int expectedWindows = 1)
    {
        RunningAppSnapshot? result = null;
        WaitUntil(() =>
        {
            process.Refresh();
            if (process.HasExited) return true;
            result = RunningAppSnapshot.Capture(PinnedApp.Load())
                .FirstOrDefault(snapshot => snapshot.ProcessName.Equals(process.ProcessName, StringComparison.OrdinalIgnoreCase));
            return result is { Windows.Length: >= 1 } && result.Windows.Length >= expectedWindows;
        }, TimeSpan.FromSeconds(5));
        return result;
    }

    private static bool HasCommands(ContextMenuStrip menu, params string[] expected)
    {
        var labels = menu.Items.Cast<ToolStripItem>()
            .Where(item => item is not ToolStripSeparator)
            .Select(item => item.Text)
            .ToArray();
        return expected.All(label => labels.Contains(label, StringComparer.Ordinal));
    }

    private static IReadOnlyList<ToolStripMenuItem> WindowEntries(ContextMenuStrip menu) =>
        menu.Items
            .OfType<ToolStripMenuItem>()
            .Where(item => item.Tag is IntPtr)
            .ToArray();

    private static bool TestAppBarGeometryHelpers()
    {
        var monitor = new Rectangle(-1920, 0, 1920, 1080);
        const int gap = 84;
        var proposed = AppBarGeometry.ProposeBottomEdge(monitor, gap);
        if (proposed.Left != monitor.Left || proposed.Right != monitor.Right) return false;
        if (proposed.Bottom != monitor.Bottom || proposed.Top != monitor.Bottom - gap) return false;

        // QUERYPOS can shrink the proposal; reassert the exact requested height from the bottom.
        var afterQuery = proposed;
        afterQuery.Top = afterQuery.Bottom - 40;
        var reasserted = AppBarGeometry.ReassertBottomHeight(afterQuery, gap);
        if (reasserted.Bottom != monitor.Bottom || reasserted.Top != monitor.Bottom - gap) return false;

        var window = AppBarGeometry.ToWindowRectangle(reasserted);
        return window.Left == monitor.Left &&
               window.Width == monitor.Width &&
               window.Top == monitor.Bottom - gap &&
               window.Height == gap;
    }

    private static bool TestAppBarRecoveryPolicy()
    {
        if (AppBarRecoveryPolicy.NextBackoffMs(0) != 500) return false;
        if (AppBarRecoveryPolicy.NextBackoffMs(1) != 1000) return false;
        if (AppBarRecoveryPolicy.NextBackoffMs(2) != 2000) return false;
        if (AppBarRecoveryPolicy.NextBackoffMs(10) != AppBarRecoveryPolicy.MaxBackoffMs) return false;

        // Unregistered always registers; success must not imply a free remove.
        if (AppBarRecoveryPolicy.DecideUnregistered() != AppBarRecoveryAction.Register) return false;
        if (AppBarRecoveryPolicy.DecideMismatch(1, removeUsedThisCycle: false) != AppBarRecoveryAction.Position) return false;
        if (AppBarRecoveryPolicy.DecideMismatch(AppBarRecoveryPolicy.SingleRemoveAtAttempt, removeUsedThisCycle: false)
            != AppBarRecoveryAction.RemoveThenRegister) return false;
        // Second remove in the same cycle is forbidden even at the remove attempt index.
        if (AppBarRecoveryPolicy.DecideMismatch(AppBarRecoveryPolicy.SingleRemoveAtAttempt, removeUsedThisCycle: true)
            != AppBarRecoveryAction.Position) return false;
        if (AppBarRecoveryPolicy.DecideMismatch(AppBarRecoveryPolicy.MaxMismatchAttemptsPerCycle, removeUsedThisCycle: true)
            != AppBarRecoveryAction.Position) return false;

        if (!AppBarRecoveryPolicy.ShouldContinue(registered: false, reservationMatches: true)) return false;
        if (!AppBarRecoveryPolicy.ShouldContinue(registered: true, reservationMatches: false)) return false;
        if (AppBarRecoveryPolicy.ShouldContinue(registered: true, reservationMatches: true)) return false;
        if (AppBarRecoveryPolicy.ShouldEnterBackoff(AppBarRecoveryPolicy.MaxMismatchAttemptsPerCycle - 1)) return false;
        if (!AppBarRecoveryPolicy.ShouldEnterBackoff(AppBarRecoveryPolicy.MaxMismatchAttemptsPerCycle)) return false;

        // Continuous mismatch: at most one remove/register per cycle, then reachable exponential backoff.
        // Cycle counters are NOT reset by successful re-registration (the original thrash defect).
        var simulation = AppBarRecoveryPolicy.SimulateContinuousMismatch(cycles: 3);
        if (simulation.RemovesPerCycle.Count != 3) return false;
        if (simulation.RemovesPerCycle.Any(count => count != 1)) return false;
        if (simulation.TotalRemoves != 3) return false;
        if (simulation.BackoffMs is not [500, 1000, 2000]) return false;
        // Within a cycle, mismatch attempts climb to the cap even across a successful re-register.
        if (simulation.PeakCycleMismatchAttempts.Any(peak => peak != AppBarRecoveryPolicy.MaxMismatchAttemptsPerCycle))
            return false;
        return true;
    }

    private static bool TestDockWindowTitle()
    {
        return DockForm.WindowTitle(preview: false) == "Vesper Dock" &&
               DockForm.WindowTitle(preview: true) == "Vesper Dock Preview";
    }

    private static bool TestDisplayRebuildPolicy()
    {
        if (DockDisplayRebuildPolicy.DebounceMilliseconds < 100 ||
            !DockDisplayRebuildPolicy.ShouldHandleDisplayChange(exiting: false, dispatcherAvailable: true) ||
            DockDisplayRebuildPolicy.ShouldHandleDisplayChange(exiting: false, dispatcherAvailable: false) ||
            DockDisplayRebuildPolicy.ShouldHandleDisplayChange(exiting: true, dispatcherAvailable: true) ||
            !DockDisplayRebuildPolicy.IsUiThread(uiThreadId: 7, currentThreadId: 7) ||
            DockDisplayRebuildPolicy.IsUiThread(uiThreadId: 7, currentThreadId: 8) ||
            !DockDisplayRebuildPolicy.ShouldSchedule(exiting: false) ||
            DockDisplayRebuildPolicy.ShouldSchedule(exiting: true) ||
            !DockDisplayRebuildPolicy.ShouldRebuild(exiting: false, rebuilding: false, pending: true) ||
            DockDisplayRebuildPolicy.ShouldRebuild(exiting: false, rebuilding: true, pending: true) ||
            DockDisplayRebuildPolicy.ShouldRebuild(exiting: true, rebuilding: false, pending: true))
        {
            return false;
        }

        // An exit signal received while display forms are torn down has no dispatcher,
        // but the request must remain pending for the replacement forms.
        var exitRequest = new DockExitRequestState();
        exitRequest.Request();
        if (!exitRequest.IsRequested ||
            exitRequest.ShouldDispatch(exiting: false, dispatcherAvailable: false) ||
            !exitRequest.IsRequested ||
            !exitRequest.ShouldDispatch(exiting: false, dispatcherAvailable: true) ||
            !exitRequest.TryConsume() ||
            exitRequest.IsRequested ||
            exitRequest.ShouldDispatch(exiting: false, dispatcherAvailable: true) ||
            exitRequest.TryConsume())
        {
            return false;
        }

        // Rebuild completion is on the UI thread even if no replacement form exists;
        // that path must still consume the one-shot exit request.
        var zeroFormReplacement = new DockExitRequestState();
        zeroFormReplacement.Request();
        if (!zeroFormReplacement.ShouldDispatchOnUiThread(exiting: false, onUiThread: true) ||
            !zeroFormReplacement.TryConsume())
        {
            return false;
        }

        var exitingRequest = new DockExitRequestState();
        exitingRequest.Request();
        return !exitingRequest.ShouldDispatch(exiting: true, dispatcherAvailable: true) &&
               exitingRequest.IsRequested &&
               exitingRequest.TryConsume();
    }

    /// <summary>
    /// Headless coverage for File Explorer dock clicks: folder-window classification must
    /// exclude the shell desktop MainWindowHandle, and launch must use %WINDIR%\explorer.exe
    /// (never shell:AppsFolder AppId). Does not start Explorer or touch production pin state.
    /// </summary>
    private static bool TestFileExplorerActivationPolicy()
    {
        if (!PinnedApp.IsExplorerFolderClass("CabinetWClass")) return false;
        if (!PinnedApp.IsExplorerFolderClass("ExploreWClass")) return false;
        if (PinnedApp.IsExplorerFolderClass("Progman")) return false;
        if (PinnedApp.IsExplorerFolderClass("WorkerW")) return false;
        if (PinnedApp.IsExplorerFolderClass("Shell_TrayWnd")) return false;
        if (PinnedApp.IsExplorerFolderClass(string.Empty)) return false;

        // Construct an in-memory pin; do not load or mutate the production pin file.
        var explorer = new PinnedApp
        {
            Name = "File Explorer",
            Patterns = ["Microsoft.Windows.Explorer", "File Explorer.lnk"],
            AppId = "Microsoft.Windows.Explorer",
            ProcessNames = ["explorer"],
            Shortcut = Path.Combine(Path.GetTempPath(), "File Explorer.lnk")
        };

        var launch = explorer.CreateLaunchStartInfo();
        if (launch is null || !launch.UseShellExecute) return false;
        var expected = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
        if (!string.Equals(launch.FileName, expected, StringComparison.OrdinalIgnoreCase)) return false;
        if (!string.Equals(launch.FileName, PinnedApp.FileExplorerExecutablePath, StringComparison.OrdinalIgnoreCase)) return false;
        if (launch.FileName.Contains("shell:AppsFolder", StringComparison.OrdinalIgnoreCase)) return false;
        if (!string.IsNullOrEmpty(launch.Arguments)) return false;

        // Other apps keep their normal launch target resolution (ExecutablePath / AppId).
        var notepad = new PinnedApp
        {
            Name = "Notepad",
            Patterns = [],
            ExecutablePath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "System32", "notepad.exe"),
            ProcessNames = ["notepad"]
        };
        var notepadLaunch = notepad.CreateLaunchStartInfo();
        if (notepadLaunch is null ||
            !string.Equals(notepadLaunch.FileName, notepad.ExecutablePath, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var packaged = new PinnedApp
        {
            Name = "Packaged App",
            AppId = "Contoso.DemoApp",
            Patterns = [],
            ProcessNames = []
        };
        var packagedLaunch = packaged.CreateLaunchStartInfo();
        if (packagedLaunch is null ||
            !string.Equals(packagedLaunch.FileName, "shell:AppsFolder\\Contoso.DemoApp", StringComparison.Ordinal) ||
            !packagedLaunch.UseShellExecute)
        {
            return false;
        }

        // Live selection against the always-present shell explorer process: every activation
        // candidate must be a real folder window; Progman/WorkerW shell desktop surfaces must not.
        // Read-only — never launches Explorer or mutates production pins.
        var activationWindows = explorer.ClosableWindows().ToHashSet();
        foreach (var window in activationWindows)
        {
            if (!PinnedApp.IsExplorerFolderWindow(window)) return false;
            var className = RunningAppSnapshot.WindowClass(window);
            if (className is not ("CabinetWClass" or "ExploreWClass")) return false;
        }

        var currentSessionId = Process.GetCurrentProcess().SessionId;
        var explorerProcessIds = new HashSet<uint>();
        foreach (var process in Process.GetProcessesByName("explorer"))
        {
            using (process)
            {
                try
                {
                    if (process.SessionId == currentSessionId)
                        explorerProcessIds.Add((uint)process.Id);
                }
                catch (InvalidOperationException) { }
            }
        }
        if (explorerProcessIds.Count == 0) return false;

        // Progman/WorkerW always exist under the shell explorer process and must never activate.
        // Also reject any non-folder explorer HWND (including MainWindowHandle helpers) if selected.
        var shellDesktopSeen = false;
        var nonFolderSelected = false;
        NativeMethods.EnumWindows((window, _) =>
        {
            NativeMethods.GetWindowThreadProcessId(window, out var processId);
            if (!explorerProcessIds.Contains(processId)) return true;
            var className = RunningAppSnapshot.WindowClass(window);
            if (className is "Progman" or "WorkerW")
            {
                shellDesktopSeen = true;
                if (activationWindows.Contains(window)) nonFolderSelected = true;
            }
            else if (!PinnedApp.IsExplorerFolderClass(className) && activationWindows.Contains(window))
            {
                nonFolderSelected = true;
            }
            return true;
        }, IntPtr.Zero);

        foreach (var process in Process.GetProcessesByName("explorer"))
        {
            using (process)
            {
                try
                {
                    if (process.SessionId != currentSessionId) continue;
                    var main = process.MainWindowHandle;
                    if (main == IntPtr.Zero) continue;
                    if (!PinnedApp.IsExplorerFolderClass(RunningAppSnapshot.WindowClass(main)) &&
                        activationWindows.Contains(main))
                    {
                        return false;
                    }
                }
                catch (InvalidOperationException) { }
            }
        }

        return shellDesktopSeen && !nonFolderSelected;
    }

    private static bool TestStaleSystemPinPolicy()
    {
        if (!PinnedApp.IsStaleSystemPin(new UserDockPin("Windows Input Experience", "TextInputHost", @"C:\Windows\TextInputHost.exe"))) return false;
        if (!PinnedApp.IsStaleSystemPin(new UserDockPin("Windows App", "Windows365", @"C:\WindowsApps\Windows365.exe"))) return false;
        if (PinnedApp.IsStaleSystemPin(new UserDockPin("Windows 365", "Windows365", @"C:\WindowsApps\Windows365.exe"))) return false;
        return !PinnedApp.IsStaleSystemPin(new UserDockPin("Sublime Text", "sublime_text", @"C:\Apps\sublime_text.exe"));
    }

    private static bool TestDockPointerInput()
    {
        var pointer = new DockPointerState();
        var threshold = new Size(10, 8);
        var start = new Point(40, 20);

        if (!pointer.Press(2, MouseButtons.Left, canReorder: false, start, threshold)) return false;
        var sameItemClick = pointer.Complete(2, MouseButtons.Left);
        if (sameItemClick.ActivateIndex != 2 || sameItemClick.ContextMenuIndex >= 0) return false;

        if (!pointer.Press(2, MouseButtons.Left, canReorder: false, start, threshold)) return false;
        if (pointer.Complete(3, MouseButtons.Left).ActivateIndex >= 0) return false;
        if (!pointer.Press(2, MouseButtons.Left, canReorder: false, start, threshold)) return false;
        if (pointer.Complete(-1, MouseButtons.Left).ActivateIndex >= 0) return false;

        if (!pointer.Press(1, MouseButtons.Right, canReorder: false, start, threshold)) return false;
        if (pointer.Complete(1, MouseButtons.Right).ContextMenuIndex != 1) return false;
        if (!pointer.Press(1, MouseButtons.Right, canReorder: false, start, threshold)) return false;
        if (pointer.Complete(2, MouseButtons.Right).ContextMenuIndex >= 0) return false;

        if (!pointer.Press(4, MouseButtons.Left, canReorder: true, start, threshold)) return false;
        if (pointer.Track(new Point(44, 23))) return false;
        if (!pointer.Track(new Point(45, 20))) return false;
        pointer.MarkReordered(6);
        var reordered = pointer.Complete(6, MouseButtons.Left);
        if (!reordered.WasDragging || !reordered.WasReordered || reordered.ActivateIndex >= 0) return false;

        if (!pointer.Press(4, MouseButtons.Left, canReorder: true, start, threshold)) return false;
        if (!pointer.Track(new Point(45, 20))) return false;
        if (pointer.Complete(4, MouseButtons.Left).ActivateIndex >= 0) return false;

        if (!pointer.Press(4, MouseButtons.Left, canReorder: true, start, threshold)) return false;
        pointer.Cancel(); // Capture loss, item removal, and disposal use this same reset path.
        var cancelled = pointer.Complete(4, MouseButtons.Left);
        if (cancelled.ActivateIndex >= 0 || cancelled.ContextMenuIndex >= 0 || cancelled.WasDragging) return false;

        var lostCapture = new DockPointerState();
        if (!lostCapture.Press(4, MouseButtons.Left, canReorder: true, start, threshold)) return false;
        if (!lostCapture.Track(new Point(45, 20))) return false;
        lostCapture.MarkReordered(6);
        lostCapture.Cancel();
        var afterCaptureLoss = lostCapture.Complete(6, MouseButtons.Left);
        if (afterCaptureLoss.ActivateIndex >= 0 || afterCaptureLoss.WasReordered) return false;

        var items = new List<int> { 3, 1, 2, 99 };
        var pins = new List<int> { 3, 1, 2 };
        DockPointerOrder.Restore(items, pins, [1, 2, 3], item => item != 99);
        return items.SequenceEqual([1, 2, 3, 99]) && pins.SequenceEqual([1, 2, 3]) &&
               DockPointerState.HasCrossedDragThreshold(start, new Point(45, 20), threshold);
    }

    private static bool TestPackagedPinIdentity()
    {
        const string outlookAppId = "Microsoft.OutlookForWindows_8wekyb3d8bbwe!Microsoft.OutlookforWindows";
        const string oldOutlookPath = @"C:\Program Files\WindowsApps\Microsoft.OutlookForWindows_1.2026.818.100_x64__8wekyb3d8bbwe\olk.exe";
        const string updatedOutlookPath = @"C:\Program Files\WindowsApps\Microsoft.OutlookForWindows_1.2026.922.300_x64__8wekyb3d8bbwe\olk.exe";
        var builtInOutlook = new PinnedApp
        {
            Name = "Outlook",
            AppId = outlookAppId,
            Patterns = [],
            ProcessNames = ["olk"]
        };
        var builtIns = new[] { builtInOutlook };

        // Existing JSON has no AppId; package family resolution ignores the changing version.
        var legacyJson = JsonSerializer.Deserialize<UserDockPin>(
            "{\"Name\":\"Microsoft Outlook\",\"ProcessName\":\"olk\",\"ExecutablePath\":\"" + oldOutlookPath.Replace("\\", "\\\\") + "\"}");
        if (legacyJson is null) return false;
        var migrated = PinnedApp.CreateUserPin(legacyJson, builtIns);
        if (migrated?.AppId != outlookAppId || migrated.ExecutablePath != oldOutlookPath) return false;
        if (migrated.CreateLaunchStartInfo()?.FileName != $"shell:AppsFolder\\{outlookAppId}") return false;

        var runningOutlook = new ProcessIdentity("olk", updatedOutlookPath, outlookAppId);
        if (!migrated.MatchesProcess(runningOutlook)) return false;
        if (migrated.MatchesProcess(new ProcessIdentity("olk", updatedOutlookPath, "Other.Package_123!App"))) return false;

        var unavailablePackage = new UserDockPin(
            "Missing app",
            "missing",
            @"C:\Program Files\WindowsApps\Contoso.Missing_1.0.0.0_x64__publisher\missing.exe");
        var unavailableResolved = PinnedApp.CreateUserPin(unavailablePackage, builtIns);
        if (unavailableResolved?.AppId is not null || unavailableResolved?.ExecutablePath != unavailablePackage.ExecutablePath) return false;
        var wrongPublisher = new UserDockPin(
            "Microsoft Outlook",
            "olk",
            @"C:\Program Files\WindowsApps\Microsoft.OutlookForWindows_1.2026.922.300_x64__otherpublisher\olk.exe");
        var wrongPublisherResolved = PinnedApp.CreateUserPin(wrongPublisher, builtIns);
        if (wrongPublisherResolved?.AppId is not null || wrongPublisherResolved?.ExecutablePath != wrongPublisher.ExecutablePath) return false;
        var ambiguousBuiltIns = new[]
        {
            builtInOutlook,
            new PinnedApp
            {
                Name = "Outlook second entry",
                AppId = "Microsoft.OutlookForWindows_8wekyb3d8bbwe!SecondApp",
                Patterns = [],
                ProcessNames = ["olk"]
            }
        };
        var ambiguousResolved = PinnedApp.CreateUserPin(
            new UserDockPin("Microsoft Outlook", "olk", oldOutlookPath),
            ambiguousBuiltIns);
        if (ambiguousResolved?.AppId is not null || ambiguousResolved?.ExecutablePath != oldOutlookPath) return false;

        // Unpackaged pins retain executable-path identity and are not assigned a package ID.
        var win32Pin = new UserDockPin("Sublime Text", "sublime_text", @"C:\Apps\sublime_text.exe");
        if (PinnedApp.CreateUserPin(win32Pin, builtIns)?.AppId is not null) return false;
        var chrome = new PinnedApp
        {
            Name = "Google Chrome",
            AppId = null,
            Patterns = [],
            ExecutablePath = @"C:\Apps\Chrome\chrome.exe",
            ProcessNames = ["chrome"]
        };
        if (!chrome.MatchesProcess(new ProcessIdentity("chrome", @"C:\Apps\Chrome\chrome.exe"))) return false;
        if (chrome.MatchesProcess(new ProcessIdentity("chrome", @"C:\Apps\Other\chrome.exe"))) return false;

        // New pin JSON persists the stable identity while keeping old fields readable.
        var roundTrip = JsonSerializer.Deserialize<UserDockPin>(JsonSerializer.Serialize(
            new UserDockPin("Microsoft Outlook", "olk", updatedOutlookPath, outlookAppId)));
        return roundTrip?.AppId == outlookAppId && roundTrip.ExecutablePath == updatedOutlookPath;
    }

    private static bool TestDockStateCaptureCache()
    {
        if (DockStateCapture.CacheWindowMilliseconds <= 0) return false;
        var pinned = PinnedApp.Load();
        var first = DockStateCapture.Capture(pinned);
        var second = DockStateCapture.Capture(pinned);
        return ReferenceEquals(first, second);
    }

    private static bool TestOverrideIconNormalization()
    {
        using var padded = new Bitmap(40, 40, PixelFormat.Format32bppArgb);
        using (var graphics = Graphics.FromImage(padded))
        using (var brush = new SolidBrush(Color.FromArgb(210, 238, 112, 76)))
        {
            graphics.Clear(Color.Transparent);
            graphics.FillRectangle(brush, 10, 10, 20, 20);
        }

        using var normalizedPadded = DockIconNormalizer.Normalize(padded, 80);
        if (normalizedPadded is null) return false;
        var paddedBounds = DockIconNormalizer.VisibleBounds(normalizedPadded);
        if (paddedBounds.IsEmpty ||
            paddedBounds.Width < 60 ||
            paddedBounds.Height < 60 ||
            Math.Abs(paddedBounds.Width - paddedBounds.Height) > 2 ||
            normalizedPadded.GetPixel(40, 40).A < 150)
        {
            return false;
        }

        using var rectangular = new Bitmap(64, 32, PixelFormat.Format32bppArgb);
        using (var graphics = Graphics.FromImage(rectangular))
        using (var brush = new SolidBrush(Color.FromArgb(255, 84, 150, 224)))
        {
            graphics.Clear(Color.Transparent);
            graphics.FillRectangle(brush, 12, 8, 40, 16);
        }

        using var normalizedRectangular = DockIconNormalizer.Normalize(rectangular, 80);
        if (normalizedRectangular is null) return false;
        var rectangularBounds = DockIconNormalizer.VisibleBounds(normalizedRectangular);
        var rectangularRatio = rectangularBounds.Height == 0
            ? 0
            : (double)rectangularBounds.Width / rectangularBounds.Height;
        if (rectangularBounds.IsEmpty || rectangularRatio < 2.1 || rectangularRatio > 2.8)
            return false;

        using var fullyTransparent = new Bitmap(40, 40, PixelFormat.Format32bppArgb);
        using (var graphics = Graphics.FromImage(fullyTransparent))
        {
            graphics.Clear(Color.Transparent);
        }
        if (DockIconNormalizer.Normalize(fullyTransparent, 80) is not null) return false;

        return RenderRequestedIconPair();
    }

    private static bool RenderRequestedIconPair()
    {
        var sourcePath = Environment.GetEnvironmentVariable("MACMAKEOVER_DOCK_ICON_RENDER_SOURCE");
        var outputDirectory = Environment.GetEnvironmentVariable("MACMAKEOVER_DOCK_ICON_RENDER_OUTPUT");
        if (string.IsNullOrWhiteSpace(sourcePath) && string.IsNullOrWhiteSpace(outputDirectory))
            return true;
        if (string.IsNullOrWhiteSpace(sourcePath) ||
            string.IsNullOrWhiteSpace(outputDirectory) ||
            !File.Exists(sourcePath))
        {
            Console.Error.WriteLine("Icon render requires valid source and output environment variables.");
            return false;
        }

        Directory.CreateDirectory(outputDirectory);
        using var source = Image.FromFile(sourcePath);
        using var before = new Bitmap(source);
        before.Save(Path.Combine(outputDirectory, "Claude-before.png"), ImageFormat.Png);
        using var after = DockIconNormalizer.Normalize(source, 256);
        if (after is null) return false;
        after.Save(Path.Combine(outputDirectory, "Claude-after.png"), ImageFormat.Png);
        return true;
    }

    private static bool TestRunningAppIconFallback(string probePath)
    {
        using var probe = StartProbe(probePath, "MacMakeover Icon Recovery Probe");
        var validWindow = IntPtr.Zero;
        try
        {
            probe.Refresh();
            validWindow = probe.MainWindowHandle;
            if (validWindow == IntPtr.Zero) return false;

            var snapshot = new RunningAppSnapshot(
                "icon-recovery",
                "Icon Recovery Probe",
                "MacMakeover.QaProbe",
                null,
                [new IntPtr(1), validWindow]);
            using (var recovered = new RunningApp(snapshot).LoadIcon(56))
            {
                if (recovered is null) return false;
            }

            // A running app with only stale handles must remain a live Dock item and render its
            // initials instead of allowing icon decoding to escape through the UI callback.
            var noIconSnapshot = new RunningAppSnapshot(
                "no-icon",
                "No Icon",
                "MacMakeover.QaProbe",
                null,
                [new IntPtr(1)]);
            using (var item = new DockItem(noIconSnapshot, 28))
            using (var surface = new Bitmap(64, 64, PixelFormat.Format32bppArgb))
            using (var graphics = Graphics.FromImage(surface))
            {
                item.SetLayout(new Rectangle(0, 0, 64, 64), 1F);
                item.Draw(graphics);
                if (!item.IsRunning || item.Name != "No Icon") return false;
            }

            using var sourceIcon = (Icon)SystemIcons.Application.Clone();
            using (var borrowedCopy = DockIconHandle.Copy(sourceIcon.Handle, 56, ownsHandle: false))
            {
                if (borrowedCopy is null) return false;
            }
            using (var borrowedCheck = sourceIcon.ToBitmap())
            {
                if (borrowedCheck.Width <= 0 || borrowedCheck.Height <= 0) return false;
            }

            var staleHandle = NativeMethods.CopyIcon(sourceIcon.Handle);
            if (staleHandle == IntPtr.Zero) return false;
            NativeMethods.DestroyIcon(staleHandle);
            using (var staleCopy = DockIconHandle.Copy(staleHandle, 56, ownsHandle: false))
            {
                if (staleCopy is not null) return false;
            }

            var ownedHandle = NativeMethods.CopyIcon(sourceIcon.Handle);
            if (ownedHandle == IntPtr.Zero) return false;
            using (var controlledFailure = DockIconHandle.Copy(
                       ownedHandle,
                       56,
                       ownsHandle: true,
                       decoder: _ => throw new ArgumentException("controlled malformed icon")))
            {
                if (controlledFailure is not null) return false;
            }
            var releasedCopy = NativeMethods.CopyIcon(ownedHandle);
            if (releasedCopy != IntPtr.Zero)
            {
                NativeMethods.DestroyIcon(releasedCopy);
                return false;
            }

            return true;
        }
        finally
        {
            if (validWindow != IntPtr.Zero && NativeMethods.IsWindow(validWindow))
            {
                NativeMethods.PostMessage(validWindow, NativeMethods.WmClose, IntPtr.Zero, IntPtr.Zero);
            }
            StopProbe(probe);
        }
    }

    private static bool TestHungIconLookup(string probePath)
    {
        using var probe = StartHungProbe(probePath);
        var window = IntPtr.Zero;
        try
        {
            probe.Refresh();
            window = probe.MainWindowHandle;
            if (window == IntPtr.Zero) return false;

            var start = Stopwatch.GetTimestamp();
            using var icon = new RunningApp(new RunningAppSnapshot(
                "hung-icon",
                "Hung Icon Probe",
                "MacMakeover.QaProbe",
                null,
                [window])).LoadIcon(56);
            var elapsedMilliseconds = (Stopwatch.GetTimestamp() - start) * 1000D / Stopwatch.Frequency;
            return elapsedMilliseconds < 1000D;
        }
        finally
        {
            if (window != IntPtr.Zero && NativeMethods.IsWindow(window))
            {
                NativeMethods.PostMessage(window, NativeMethods.WmClose, IntPtr.Zero, IntPtr.Zero);
            }
            StopProbe(probe);
        }
    }

    private static void StopProbe(Process probe)
    {
        if (probe.WaitForExit(3000)) return;
        try
        {
            if (!probe.HasExited) probe.Kill(entireProcessTree: true);
        }
        catch (InvalidOperationException) { }
        catch (System.ComponentModel.Win32Exception) { }
        try { probe.WaitForExit(1000); }
        catch (InvalidOperationException) { }
    }

    private static bool WaitUntil(Func<bool> predicate, TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        do
        {
            Application.DoEvents();
            if (predicate()) return true;
            Thread.Sleep(40);
        } while (DateTime.UtcNow < deadline);
        return predicate();
    }
}

internal static class DockDisplayRebuildPolicy
{
    internal const int DebounceMilliseconds = 200;

    internal static bool ShouldHandleDisplayChange(bool exiting, bool dispatcherAvailable) =>
        !exiting && dispatcherAvailable;

    internal static bool IsUiThread(int uiThreadId, int currentThreadId) =>
        uiThreadId == currentThreadId;

    internal static bool ShouldSchedule(bool exiting) => !exiting;

    internal static bool ShouldRebuild(bool exiting, bool rebuilding, bool pending) =>
        !exiting && !rebuilding && pending;
}

internal sealed class DockExitRequestState
{
    private int _requested;

    public void Request() => Volatile.Write(ref _requested, 1);

    public bool ShouldDispatch(bool exiting, bool dispatcherAvailable) =>
        !exiting && dispatcherAvailable && Volatile.Read(ref _requested) != 0;

    public bool ShouldDispatchOnUiThread(bool exiting, bool onUiThread) =>
        !exiting && onUiThread && Volatile.Read(ref _requested) != 0;

    public bool TryConsume() => Interlocked.Exchange(ref _requested, 0) != 0;

    internal bool IsRequested => Volatile.Read(ref _requested) != 0;
}

internal enum AppBarRecoveryAction
{
    None,
    Position,
    Register,
    RemoveThenRegister
}

internal readonly record struct AppBarMismatchSimulation(
    IReadOnlyList<int> RemovesPerCycle,
    IReadOnlyList<int> PeakCycleMismatchAttempts,
    IReadOnlyList<int> BackoffMs)
{
    public int TotalRemoves => RemovesPerCycle.Sum();
}

/// <summary>
/// Pure AppBar rectangle helpers. These encode the documented bottom-edge proposal
/// sequence without calling SHAppBarMessage, so headless tests can cover geometry only.
/// </summary>
internal static class AppBarGeometry
{
    public static NativeMethods.Rect ProposeBottomEdge(Rectangle monitorBounds, int height)
    {
        var safeHeight = Math.Max(1, height);
        return new NativeMethods.Rect
        {
            Left = monitorBounds.Left,
            Top = monitorBounds.Bottom - safeHeight,
            Right = monitorBounds.Right,
            Bottom = monitorBounds.Bottom
        };
    }

    public static NativeMethods.Rect ReassertBottomHeight(NativeMethods.Rect afterQuery, int height)
    {
        var safeHeight = Math.Max(1, height);
        afterQuery.Top = afterQuery.Bottom - safeHeight;
        return afterQuery;
    }

    public static Rectangle ToWindowRectangle(NativeMethods.Rect bounds)
    {
        var width = Math.Max(1, bounds.Right - bounds.Left);
        var height = Math.Max(1, bounds.Bottom - bounds.Top);
        return new Rectangle(bounds.Left, bounds.Top, width, height);
    }
}

/// <summary>
/// Pure recovery decisions for AppBar registration. Cycle mismatch attempts are
/// monotonic and survive successful re-registration; remove/register is limited to
/// once per cycle so continuous mismatch reaches exponential backoff.
/// </summary>
internal static class AppBarRecoveryPolicy
{
    public const int MaxMismatchAttemptsPerCycle = 6;
    public const int SingleRemoveAtAttempt = 3;
    public const int MinBackoffMs = 500;
    public const int MaxBackoffMs = 8000;
    public const int VerifyIntervalMs = 300;
    public const int PostRemoveRegisterDelayMs = 200;

    public static int NextBackoffMs(int failureStreak)
    {
        var shift = Math.Clamp(failureStreak, 0, 4);
        return Math.Min(MaxBackoffMs, MinBackoffMs << shift);
    }

    public static AppBarRecoveryAction DecideUnregistered() => AppBarRecoveryAction.Register;

    /// <param name="cycleMismatchAttempts">
    /// Monotonic mismatch count within the current cycle (already incremented for this step).
    /// Must not be reset by a successful ABM_NEW inside the same cycle.
    /// </param>
    /// <param name="removeUsedThisCycle">
    /// True after the single permitted RemoveThenRegister for this cycle.
    /// </param>
    public static AppBarRecoveryAction DecideMismatch(int cycleMismatchAttempts, bool removeUsedThisCycle)
    {
        if (!removeUsedThisCycle && cycleMismatchAttempts == SingleRemoveAtAttempt)
            return AppBarRecoveryAction.RemoveThenRegister;
        return AppBarRecoveryAction.Position;
    }

    public static bool ShouldContinue(bool registered, bool reservationMatches) =>
        !registered || !reservationMatches;

    public static bool ShouldEnterBackoff(int cycleMismatchAttempts) =>
        cycleMismatchAttempts >= MaxMismatchAttemptsPerCycle;

    public static string FormatStatus(string phase, int detail = 0) =>
        detail == 0 ? phase : $"{phase}:{detail}";

    /// <summary>
    /// Deterministic continuous-mismatch simulation (register always succeeds).
    /// Shows bounded remove frequency and reachable exponential backoff — not Win32 coverage.
    /// </summary>
    public static AppBarMismatchSimulation SimulateContinuousMismatch(int cycles)
    {
        var removesPerCycle = new List<int>(cycles);
        var peaks = new List<int>(cycles);
        var backoffs = new List<int>(cycles);
        var registered = true;
        var failureStreak = 0;

        for (var cycle = 0; cycle < cycles; cycle++)
        {
            var cycleMismatchAttempts = 0;
            var removeUsedThisCycle = false;
            var removes = 0;

            while (true)
            {
                if (!registered)
                {
                    // Successful re-registration must leave cycleMismatchAttempts untouched.
                    _ = DecideUnregistered();
                    registered = true;
                    continue;
                }

                cycleMismatchAttempts++;
                var action = DecideMismatch(cycleMismatchAttempts, removeUsedThisCycle);
                if (action == AppBarRecoveryAction.RemoveThenRegister)
                {
                    removes++;
                    removeUsedThisCycle = true;
                    registered = false;
                    continue;
                }

                if (ShouldEnterBackoff(cycleMismatchAttempts))
                {
                    removesPerCycle.Add(removes);
                    peaks.Add(cycleMismatchAttempts);
                    // First exhausted cycle backs off at streak 0 (500ms); then streak rises.
                    backoffs.Add(NextBackoffMs(failureStreak));
                    failureStreak++;
                    // Next cycle starts after backoff: cycle counters reset, failureStreak keeps rising.
                    break;
                }
            }
        }

        return new AppBarMismatchSimulation(removesPerCycle, peaks, backoffs);
    }
}

internal enum AppBarShellEvent
{
    PosChanged,
    TaskbarCreated,
    DpiChanged
}

internal sealed class WorkAreaGapForm : Form
{
    private const int LogicalGap = 8;
    private const int WmNcHitTest = 0x0084;
    private static readonly IntPtr HtTransparent = new(-1);
    private readonly Screen _screen;
    private readonly uint _callbackMessage;
    private readonly uint _taskbarCreatedMessage;
    private readonly System.Windows.Forms.Timer _recoveryTimer = new() { Interval = AppBarRecoveryPolicy.VerifyIntervalMs };
    private bool _registered;
    private bool _operationPending;
    private bool _removeUsedThisCycle;
    private int _cycleMismatchAttempts;
    private int _stableSettleSamples;
    private int _failureStreak;

    /// <summary>Last recovery outcome for diagnostics; not a Win32 integration assertion surface.</summary>
    internal string LastRecoveryStatus { get; private set; } = AppBarRecoveryPolicy.FormatStatus("idle");
    internal string ReservationDiagnostics =>
        DockModeDiagnostics.DescribeReservation(_screen, ExpectedReservation(), LastRecoveryStatus);

    public WorkAreaGapForm(Screen screen)
    {
        Text = "Vesper Dock Work Area";
        _screen = screen;
        _callbackMessage = NativeMethods.RegisterWindowMessage($"MacMakeover.Dock.WorkAreaGap.{Environment.ProcessId}.{screen.DeviceName}");
        _taskbarCreatedMessage = NativeMethods.RegisterWindowMessage("TaskbarCreated");
        AutoScaleMode = AutoScaleMode.None;
        StartPosition = FormStartPosition.Manual;
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        TopMost = false;
        Enabled = false;
        Opacity = 0;
        // Initial bounds match the expected bottom-edge reservation; AppBar SETPOS owns the final rect.
        var initialGap = ExpectedReservation(DeviceDpi);
        var initial = AppBarGeometry.ProposeBottomEdge(screen.Bounds, initialGap);
        Bounds = AppBarGeometry.ToWindowRectangle(initial);
        _recoveryTimer.Tick += (_, _) => OnRecoveryTick();
        Shown += (_, _) =>
        {
            RegisterAndPosition();
            StartRecoveryCycle();
        };
        DpiChanged += (_, _) => QueueShellEvent(AppBarShellEvent.DpiChanged);
    }

    protected override bool ShowWithoutActivation => true;
    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ExStyle |= NativeMethods.WsExToolWindow | NativeMethods.WsExNoActivate |
                NativeMethods.WsExTransparent | NativeMethods.WsExLayered;
            return cp;
        }
    }

    private NativeMethods.AppBarData CreateAppBarData() => new()
    {
        Size = Marshal.SizeOf<NativeMethods.AppBarData>(),
        Window = Handle,
        CallbackMessage = _callbackMessage,
        Edge = NativeMethods.AbeBottom
    };

    private void RegisterAndPosition()
    {
        if (!TryRegister()) return;
        PositionAppBar();
    }

    private bool TryRegister()
    {
        if (_registered) return true;
        if (IsDisposed || !IsHandleCreated) return false;
        var registration = CreateAppBarData();
        _registered = NativeMethods.SHAppBarMessage(NativeMethods.AbmNew, ref registration) != UIntPtr.Zero;
        LastRecoveryStatus = _registered
            ? AppBarRecoveryPolicy.FormatStatus("registered")
            : AppBarRecoveryPolicy.FormatStatus("register-failed", _failureStreak + 1);
        return _registered;
    }

    private void PositionAppBar()
    {
        if (!_registered || IsDisposed || !IsHandleCreated) return;
        var previousDpiContext = NativeMethods.SetThreadDpiAwarenessContext(
            NativeMethods.DpiAwarenessContextPerMonitorAwareV2);
        try
        {
            // Hidden taskbar windows remain alive for Explorer ownership but no longer
            // reserve work area on current Windows builds. Own the full dock height and
            // breathing room here so maximized applications can never cover the dock.
            var gap = ExpectedReservation();
            var data = CreateAppBarData();
            // Documented bottom-edge AppBar sequence: propose the actual edge rectangle,
            // reassert the exact requested height after QUERYPOS, then SETPOS and match HWND.
            data.Bounds = AppBarGeometry.ProposeBottomEdge(_screen.Bounds, gap);
            NativeMethods.SHAppBarMessage(NativeMethods.AbmQueryPos, ref data);
            data.Bounds = AppBarGeometry.ReassertBottomHeight(data.Bounds, gap);
            NativeMethods.SHAppBarMessage(NativeMethods.AbmSetPos, ref data);
            var window = AppBarGeometry.ToWindowRectangle(data.Bounds);
            NativeMethods.SetWindowPos(
                Handle,
                NativeMethods.HwndBottom,
                window.Left,
                window.Top,
                window.Width,
                window.Height,
                NativeMethods.SwpNoActivate | NativeMethods.SwpShowWindow);
            LastRecoveryStatus = AppBarRecoveryPolicy.FormatStatus("positioned", gap);
        }
        finally
        {
            if (previousDpiContext != IntPtr.Zero)
            {
                NativeMethods.SetThreadDpiAwarenessContext(previousDpiContext);
            }
        }
    }

    protected override void WndProc(ref Message message)
    {
        if (_taskbarCreatedMessage != 0 && message.Msg == _taskbarCreatedMessage)
        {
            QueueShellEvent(AppBarShellEvent.TaskbarCreated);
        }
        else if (_callbackMessage != 0 && message.Msg == _callbackMessage &&
                 message.WParam.ToInt32() == NativeMethods.AbnPosChanged)
        {
            QueueShellEvent(AppBarShellEvent.PosChanged);
        }
        if (message.Msg == WmNcHitTest)
        {
            message.Result = HtTransparent;
            return;
        }
        base.WndProc(ref message);
    }

    private void QueueShellEvent(AppBarShellEvent shellEvent)
    {
        // Coalesce overlapping shell/DPI work onto a single UI-queue operation.
        if (_operationPending || IsDisposed) return;
        _operationPending = true;
        try
        {
            BeginInvoke(new Action(() =>
            {
                _operationPending = false;
                if (IsDisposed) return;
                HandleShellEvent(shellEvent);
            }));
        }
        catch (ObjectDisposedException)
        {
            // ObjectDisposedException : InvalidOperationException — catch concrete first.
            _operationPending = false;
        }
        catch (InvalidOperationException)
        {
            _operationPending = false;
        }
    }

    private void HandleShellEvent(AppBarShellEvent shellEvent)
    {
        switch (shellEvent)
        {
            case AppBarShellEvent.TaskbarCreated:
                // Explorer recreated the taskbar. Only clear registration after a real ABM_REMOVE
                // when we still believe we own one — never mark false without REMOVE while registered.
                if (_registered) TryRemove();
                RegisterAndPosition();
                StartRecoveryCycle();
                break;
            case AppBarShellEvent.DpiChanged:
                // Expected reservation height changed; reassert geometry and start a fresh cycle.
                if (_registered) PositionAppBar();
                else RegisterAndPosition();
                StartRecoveryCycle();
                break;
            default:
                if (_registered) PositionAppBar();
                else RegisterAndPosition();
                EnsureRecoveryRunning();
                break;
        }
    }

    /// <summary>
    /// Begin a new recovery cycle. Resets cycle-local counters only; failureStreak
    /// clears solely after two stable matching samples.
    /// </summary>
    private void StartRecoveryCycle()
    {
        if (IsDisposed) return;
        _cycleMismatchAttempts = 0;
        _removeUsedThisCycle = false;
        _stableSettleSamples = 0;
        ScheduleRecovery(AppBarRecoveryPolicy.VerifyIntervalMs);
    }

    private void EnsureRecoveryRunning()
    {
        if (IsDisposed || _recoveryTimer.Enabled) return;
        StartRecoveryCycle();
    }

    private void ScheduleRecovery(int delayMs)
    {
        if (IsDisposed) return;
        _recoveryTimer.Stop();
        _recoveryTimer.Interval = Math.Max(50, delayMs);
        _recoveryTimer.Start();
    }

    private void OnRecoveryTick()
    {
        if (IsDisposed)
        {
            _recoveryTimer.Stop();
            return;
        }

        // Never permanently give up solely because registration is false.
        // Successful re-registration must NOT reset _cycleMismatchAttempts (thrash defect).
        if (!_registered)
        {
            if (!TryRegister())
            {
                LastRecoveryStatus = AppBarRecoveryPolicy.FormatStatus("register-failed", _failureStreak + 1);
                var registerBackoff = AppBarRecoveryPolicy.NextBackoffMs(_failureStreak);
                _failureStreak++;
                ScheduleRecovery(registerBackoff);
                return;
            }
            PositionAppBar();
            _stableSettleSamples = 0;
            ScheduleRecovery(AppBarRecoveryPolicy.VerifyIntervalMs);
            return;
        }

        if (ActualReservation() == ExpectedReservation())
        {
            if (++_stableSettleSamples >= 2)
            {
                // Only stable match resets cycle counters and failure streak.
                _failureStreak = 0;
                _cycleMismatchAttempts = 0;
                _removeUsedThisCycle = false;
                LastRecoveryStatus = AppBarRecoveryPolicy.FormatStatus("stable");
                _recoveryTimer.Stop();
                return;
            }
            ScheduleRecovery(AppBarRecoveryPolicy.VerifyIntervalMs);
            return;
        }

        _stableSettleSamples = 0;
        _cycleMismatchAttempts++;
        var action = AppBarRecoveryPolicy.DecideMismatch(_cycleMismatchAttempts, _removeUsedThisCycle);

        if (action == AppBarRecoveryAction.RemoveThenRegister)
        {
            TryRemove();
            _removeUsedThisCycle = true;
            // Never terminate immediately after ABM_REMOVE: next tick registers via !_registered.
            LastRecoveryStatus = AppBarRecoveryPolicy.FormatStatus("removed-pending-register", _cycleMismatchAttempts);
            ScheduleRecovery(AppBarRecoveryPolicy.PostRemoveRegisterDelayMs);
            return;
        }

        PositionAppBar();
        LastRecoveryStatus = AppBarRecoveryPolicy.FormatStatus("reposition", _cycleMismatchAttempts);

        if (AppBarRecoveryPolicy.ShouldEnterBackoff(_cycleMismatchAttempts))
        {
            // End of cycle: reset cycle-local counters only; streak drives exponential backoff.
            var cycleBackoff = AppBarRecoveryPolicy.NextBackoffMs(_failureStreak);
            _failureStreak++;
            _cycleMismatchAttempts = 0;
            _removeUsedThisCycle = false;
            LastRecoveryStatus = AppBarRecoveryPolicy.FormatStatus("backoff", _failureStreak);
            ScheduleRecovery(cycleBackoff);
            return;
        }

        ScheduleRecovery(AppBarRecoveryPolicy.VerifyIntervalMs);
    }

    public void EnsureReserved()
    {
        if (IsDisposed || _recoveryTimer.Enabled) return;
        if (AppBarRecoveryPolicy.ShouldContinue(_registered, ActualReservation() == ExpectedReservation()))
            StartRecoveryCycle();
    }

    internal bool ReservationReady => !IsDisposed && IsHandleCreated && _registered &&
        ActualReservation() == ExpectedReservation();

    private int ActualReservation() => _screen.Bounds.Bottom - _screen.WorkingArea.Bottom;

    private int ExpectedReservation() => ExpectedReservation(DeviceDpi);

    private int ExpectedReservation(int fallbackDpi)
    {
        var targetDpi = DisplayScale.DpiFor(_screen, fallbackDpi);
        var visualScale = DisplayScale.For(_screen, targetDpi);
        return (int)Math.Round(48 * visualScale) +
               (int)Math.Round(LogicalGap * visualScale);
    }

    private void TryRemove()
    {
        if (!_registered || !IsHandleCreated) return;
        var removal = CreateAppBarData();
        NativeMethods.SHAppBarMessage(NativeMethods.AbmRemove, ref removal);
        _registered = false;
    }

    internal void ReleaseAppBarForDisplayRebuild()
    {
        // Remove while the reservation HWND is still valid; Close can destroy the
        // handle before Dispose runs, which would otherwise skip ABM_REMOVE.
        if (IsHandleCreated) TryRemove();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _recoveryTimer.Stop();
            _recoveryTimer.Dispose();
        }
        if (_registered && IsHandleCreated)
        {
            var data = CreateAppBarData();
            NativeMethods.SHAppBarMessage(NativeMethods.AbmRemove, ref data);
            _registered = false;
        }
        base.Dispose(disposing);
    }
}

internal sealed record DockStateSnapshot(
    IReadOnlyList<ProcessIdentity> PinnedProcesses,
    IReadOnlyList<RunningAppSnapshot> RunningApps);

/// <summary>
/// Shares the expensive process/window snapshot between Dock forms that refresh in
/// the same display tick. Each form still owns its UI application and generation
/// checks; this cache only removes duplicate read-only discovery work.
/// </summary>
internal static class DockStateCapture
{
    internal static int CacheWindowMilliseconds => 400;
    private static readonly long CacheWindowTicks =
        Math.Max(1, Stopwatch.Frequency * CacheWindowMilliseconds / 1000);
    private static CacheEntry? _cache;

    public static DockStateSnapshot Capture(IReadOnlyList<PinnedApp> pinnedApps)
    {
        var signature = PinSignature(pinnedApps);
        CacheEntry entry;
        while (true)
        {
            var current = Volatile.Read(ref _cache);
            if (current is not null && current.IsReusable(signature))
            {
                entry = current;
                break;
            }

            var candidate = new CacheEntry(signature, pinnedApps);
            if (ReferenceEquals(Interlocked.CompareExchange(ref _cache, candidate, current), current))
            {
                entry = candidate;
                break;
            }
        }

        try
        {
            return entry.Value.Value;
        }
        catch
        {
            Interlocked.CompareExchange(ref _cache, null, entry);
            throw;
        }
    }

    private static DockStateSnapshot CaptureUncached(IReadOnlyList<PinnedApp> pinnedApps)
    {
        var pinnedProcesses = CapturePinnedProcesses(pinnedApps);
        var runningApps = RunningAppSnapshot.Capture(pinnedApps, pinnedProcesses.ByProcessId);
        return new DockStateSnapshot(pinnedProcesses.Identities, runningApps);
    }

    private static PinnedProcessCapture CapturePinnedProcesses(IReadOnlyList<PinnedApp> pinnedApps)
    {
        var pinnedProcessNames = pinnedApps
            .SelectMany(app => app.ProcessNames)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var identities = new List<ProcessIdentity>();
        var byProcessId = new Dictionary<uint, ProcessIdentity>();
        foreach (var process in Process.GetProcesses())
        {
            try
            {
                var processName = process.ProcessName;
                if (!pinnedProcessNames.Contains(processName)) continue;
                var identity = ProcessIdentityReader.TryRead(process);
                if (identity is null) continue;
                identities.Add(identity);
                byProcessId[(uint)process.Id] = identity;
            }
            catch (System.ComponentModel.Win32Exception) { }
            catch (ArgumentException) { }
            catch (InvalidOperationException) { }
            finally { process.Dispose(); }
        }
        return new PinnedProcessCapture(identities, byProcessId);
    }

    private static string PinSignature(IReadOnlyList<PinnedApp> pinnedApps)
    {
        var signature = new StringBuilder();
        foreach (var app in pinnedApps)
        {
            AppendPart(signature, app.Name);
            AppendPart(signature, app.AppId);
            AppendPart(signature, app.Shortcut);
            AppendPart(signature, app.ExecutablePath);
            AppendPart(signature, app.IsUserPin ? "1" : "0");
            foreach (var pattern in app.Patterns) AppendPart(signature, pattern);
            signature.Append('\u001D');
            foreach (var processName in app.ProcessNames) AppendPart(signature, processName);
            signature.Append('\u001E');
        }
        return signature.ToString();
    }

    private static void AppendPart(StringBuilder target, string? value)
    {
        var text = value ?? string.Empty;
        target.Append(text.Length).Append(':').Append(text).Append('|');
    }

    private sealed class CacheEntry
    {
        private long _capturedTimestamp;

        public CacheEntry(string signature, IReadOnlyList<PinnedApp> pinnedApps)
        {
            Signature = signature;
            Value = new Lazy<DockStateSnapshot>(() =>
            {
                var result = CaptureUncached(pinnedApps);
                Volatile.Write(ref _capturedTimestamp, Stopwatch.GetTimestamp());
                return result;
            }, LazyThreadSafetyMode.ExecutionAndPublication);
        }

        public string Signature { get; }
        public Lazy<DockStateSnapshot> Value { get; }

        public bool IsReusable(string signature)
        {
            if (!string.Equals(Signature, signature, StringComparison.Ordinal)) return false;
            if (!Value.IsValueCreated) return true;
            var capturedTimestamp = Volatile.Read(ref _capturedTimestamp);
            var now = Stopwatch.GetTimestamp();
            var elapsed = now - capturedTimestamp;
            return capturedTimestamp != 0 && elapsed >= 0 && elapsed <= CacheWindowTicks;
        }
    }

    private sealed record PinnedProcessCapture(
        IReadOnlyList<ProcessIdentity> Identities,
        IReadOnlyDictionary<uint, ProcessIdentity> ByProcessId);
}

internal readonly record struct DockPointerCompletion(
    int ActivateIndex,
    int ContextMenuIndex,
    bool WasDragging,
    bool WasReordered);

/// <summary>Pure pointer-sequence state so press, capture-loss, and drag cases can be tested without launching apps.</summary>
internal sealed class DockPointerState
{
    private bool _canReorder;
    private Point _start;
    private Size _dragThreshold;

    internal int PressedItemIndex { get; private set; } = -1;
    internal int DraggedItemIndex { get; private set; } = -1;
    internal MouseButtons PressedButton { get; private set; }
    internal bool IsDragging { get; private set; }
    internal bool WasReordered { get; private set; }
    internal bool HasPress => PressedItemIndex >= 0;

    internal bool Press(int itemIndex, MouseButtons button, bool canReorder, Point location, Size dragThreshold)
    {
        Cancel();
        if (itemIndex < 0 || button is not (MouseButtons.Left or MouseButtons.Right)) return false;
        PressedItemIndex = itemIndex;
        PressedButton = button;
        _canReorder = canReorder && button == MouseButtons.Left;
        _start = location;
        _dragThreshold = new Size(Math.Max(1, dragThreshold.Width), Math.Max(1, dragThreshold.Height));
        return true;
    }

    internal bool Track(Point location)
    {
        if (!HasPress || !_canReorder || IsDragging ||
            !HasCrossedDragThreshold(_start, location, _dragThreshold)) return false;
        IsDragging = true;
        DraggedItemIndex = PressedItemIndex;
        return true;
    }

    internal void MarkReordered(int newIndex)
    {
        if (!IsDragging || newIndex < 0) return;
        DraggedItemIndex = newIndex;
        WasReordered = true;
    }

    internal DockPointerCompletion Complete(int releasedItemIndex, MouseButtons button)
    {
        var sameItem = HasPress && releasedItemIndex == PressedItemIndex && button == PressedButton;
        var result = new DockPointerCompletion(
            sameItem && !IsDragging && PressedButton == MouseButtons.Left ? PressedItemIndex : -1,
            sameItem && !IsDragging && PressedButton == MouseButtons.Right ? PressedItemIndex : -1,
            IsDragging,
            WasReordered);
        Cancel();
        return result;
    }

    internal void Cancel()
    {
        PressedItemIndex = -1;
        DraggedItemIndex = -1;
        PressedButton = MouseButtons.None;
        _canReorder = false;
        _start = Point.Empty;
        _dragThreshold = Size.Empty;
        IsDragging = false;
        WasReordered = false;
    }

    internal static bool HasCrossedDragThreshold(Point start, Point current, Size threshold)
    {
        var safe = new Size(Math.Max(1, threshold.Width), Math.Max(1, threshold.Height));
        var dragRectangle = new Rectangle(
            start.X - safe.Width / 2,
            start.Y - safe.Height / 2,
            safe.Width,
            safe.Height);
        return !dragRectangle.Contains(current);
    }
}

internal static class DockPointerOrder
{
    internal static void Restore<T>(
        IList<T> items,
        IList<T> pinnedItems,
        IReadOnlyList<T> originalPinnedItems,
        Func<T, bool> isPinned)
    {
        var existing = items.ToHashSet();
        var restoredPins = originalPinnedItems.Where(existing.Contains).ToArray();
        var runningItems = items.Where(item => !isPinned(item)).ToArray();

        pinnedItems.Clear();
        foreach (var item in restoredPins) pinnedItems.Add(item);
        items.Clear();
        foreach (var item in restoredPins) items.Add(item);
        foreach (var item in runningItems) items.Add(item);
    }
}

internal sealed class DockHoverAnimation
{
    private const double DurationMilliseconds = 120;
    private float _from;
    private float _target;
    private long _startedAt;

    internal float Progress { get; private set; }
    internal bool IsSettled => Progress == _target;

    internal bool SetTarget(bool hovered, long timestamp)
    {
        var target = hovered ? 1F : 0F;
        if (_target == target) return false;
        _from = Progress;
        _target = target;
        _startedAt = timestamp;
        return true;
    }

    internal bool Advance(long timestamp)
    {
        if (IsSettled) return false;
        var elapsedMilliseconds = Math.Max(0, timestamp - _startedAt) * 1000D / Stopwatch.Frequency;
        var linear = (float)Math.Clamp(elapsedMilliseconds / DurationMilliseconds, 0D, 1D);
        var eased = linear * linear * (3F - 2F * linear);
        var next = _from + (_target - _from) * eased;
        if (linear >= 1F)
        {
            var changed = Progress != _target;
            Progress = _target;
            return changed;
        }
        if (Math.Abs(next - Progress) < 0.0001F) return false;
        Progress = next;
        return true;
    }

    internal void Snap(bool hovered)
    {
        _target = hovered ? 1F : 0F;
        _from = _target;
        Progress = _target;
        _startedAt = 0;
    }
}

internal static class DockHoverAnimationTests
{
    internal static bool Run()
    {
        var animation = new DockHoverAnimation();
        var start = Stopwatch.GetTimestamp();
        if (!animation.SetTarget(true, start)) return false;
        if (!animation.Advance(start + Stopwatch.Frequency / 20)) return false;
        var beforeRepeatedMove = animation.Progress;
        if (beforeRepeatedMove <= 0F || beforeRepeatedMove >= 1F) return false;
        if (animation.SetTarget(true, start + Stopwatch.Frequency / 20)) return false;
        if (!animation.Advance(start + Stopwatch.Frequency * 7 / 100)) return false;
        if (animation.Progress <= beforeRepeatedMove) return false;

        var fadeStart = start + Stopwatch.Frequency * 7 / 100;
        if (!animation.SetTarget(false, fadeStart)) return false;
        if (!animation.Advance(fadeStart + Stopwatch.Frequency * 12 / 100)) return false;
        return animation.Progress == 0F && animation.IsSettled;
    }
}

internal static class DockPointerMetrics
{
    private const int SmCxDrag = 68;
    private const int SmCyDrag = 69;

    [DllImport("user32.dll", EntryPoint = "GetDpiForWindow")]
    private static extern uint GetDpiForWindow(IntPtr window);

    [DllImport("user32.dll", EntryPoint = "GetSystemMetricsForDpi")]
    private static extern int GetSystemMetricsForDpi(int index, uint dpi);

    internal static Size DragThreshold(IntPtr window)
    {
        try
        {
            var dpi = GetDpiForWindow(window);
            if (dpi > 0)
            {
                var width = GetSystemMetricsForDpi(SmCxDrag, dpi);
                var height = GetSystemMetricsForDpi(SmCyDrag, dpi);
                if (width > 0 && height > 0) return new Size(width, height);
            }
        }
        catch (EntryPointNotFoundException) { }
        catch (DllNotFoundException) { }
        return SystemInformation.DragSize;
    }
}

internal static class DockAnimationSettings
{
    private const uint SpiGetClientAreaAnimation = 0x1042;

    [DllImport("user32.dll", EntryPoint = "SystemParametersInfoW", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SystemParametersInfo(
        uint action,
        uint parameter,
        [MarshalAs(UnmanagedType.Bool)] out bool value,
        uint flags);

    internal static bool IsEnabled()
    {
        try
        {
            return SystemParametersInfo(SpiGetClientAreaAnimation, 0, out var enabled, 0) && enabled;
        }
        catch (EntryPointNotFoundException) { return true; }
        catch (DllNotFoundException) { return true; }
    }
}

internal sealed class DockForm : Form
{
    private const int LogicalHeight = 48;
    private const int SlotWidth = 44;
    private const int IconSize = 28;
    private const int HorizontalPadding = 22;
    private readonly Screen _screen;
    private readonly bool _preview;
    private IReadOnlyList<PinnedApp> _pinnedApps;
    private readonly List<DockItem> _items = [];
    private readonly List<DockItem> _pinnedItems = [];
    private readonly Dictionary<string, DockItem> _runningItems = new(StringComparer.OrdinalIgnoreCase);
    private readonly ToolTip _toolTip = new() { InitialDelay = 450, ReshowDelay = 100, AutoPopDelay = 5000 };
    private readonly System.Windows.Forms.Timer _stateTimer = new() { Interval = 1000 };
    private readonly System.Windows.Forms.Timer _hoverAnimationTimer = new() { Interval = 15 };
    private readonly DockPointerState _pointer = new();
    private ContextMenuStrip? _appMenu;
    private List<DockItem>? _dragOriginalPinnedItems;
    private Rectangle _frame;
    private float _visualScale = 1F;
    private int _hoveredItem = -1;
    private int _refreshInFlight;
    private int _refreshQueued;
    private int _refreshGeneration;
    private bool _aiHidden;
    private bool _finishingPointer;
    private bool _reloadPinsPending;
    private (IReadOnlyList<ProcessIdentity> Processes, IReadOnlyList<RunningAppSnapshot> Apps, int Generation)? _deferredState;
    private Bitmap? _backgroundCache;
    private (Size ClientSize, Rectangle Frame, Rectangle ScreenBounds, float VisualScale, int Top, long WallpaperVersion) _backgroundKey;
    private int _backgroundRenderCount;

    internal int BackgroundRenderCount => _backgroundRenderCount;

    internal static string WindowTitle(bool preview) =>
        preview ? "Vesper Dock Preview" : "Vesper Dock";

    public DockForm(Screen screen, IReadOnlyList<PinnedApp> apps, bool preview, bool previewHover)
    {
        _screen = screen;
        _preview = preview;
        _pinnedApps = apps;
        _aiHidden = AiVisibilityPreference.IsHidden();
        Text = WindowTitle(preview);
        AutoScaleMode = AutoScaleMode.None;
        StartPosition = FormStartPosition.Manual;
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        TopMost = true;
        BackColor = Color.FromArgb(16, 18, 28);
        DoubleBuffered = true;
        foreach (var app in DockAiApps.VisiblePins(apps, _aiHidden))
        {
            var item = new DockItem(app, IconSize);
            AttachItem(item);
            _items.Add(item);
            _pinnedItems.Add(item);
        }
        if (preview && previewHover)
        {
            _hoveredItem = Math.Min(4, _items.Count - 1);
            if (_hoveredItem >= 0) _items[_hoveredItem].SnapHoverTarget(true);
        }
        MouseMove += OnDockMouseMove;
        MouseLeave += OnDockMouseLeave;
        MouseDown += OnDockMouseDown;
        MouseUp += OnDockMouseUp;
        MouseCaptureChanged += OnDockMouseCaptureChanged;
        Shown += (_, _) =>
        {
            RequestArtwork();
            Location = _screen.Bounds.Location;
            BeginInvoke(new Action(() =>
            {
                RefreshDockState();
                PositionDock();
            }));
        };
        DpiChanged += (_, _) => BeginInvoke(new Action(PositionDock));
        _stateTimer.Tick += (_, _) => OnDockStateTick();
        _stateTimer.Start();
        _hoverAnimationTimer.Tick += OnHoverAnimationTick;
        DockPinStore.Changed += OnPinsChanged;
    }

    protected override bool ShowWithoutActivation => true;
    protected override CreateParams CreateParams { get { var cp = base.CreateParams; cp.ExStyle |= NativeMethods.WsExToolWindow | NativeMethods.WsExNoActivate; return cp; } }

    public void EnsureVisible()
    {
        if (_preview || IsDisposed || !IsHandleCreated) return;
        var extendedStyle = NativeMethods.GetWindowLongPtr(Handle, NativeMethods.GwlExStyle).ToInt64();
        var needsRepair = !NativeMethods.IsWindowVisible(Handle) ||
                          (extendedStyle & NativeMethods.WsExTopMost) == 0;
        var foreground = NativeMethods.GetForegroundWindow();
        if (!needsRepair && foreground != IntPtr.Zero && foreground != Handle &&
            NativeMethods.GetWindowRect(foreground, out var foregroundBounds))
        {
            needsRepair = IsAbove(foreground, Handle) &&
                          foregroundBounds.Left <= _screen.Bounds.Left &&
                          foregroundBounds.Top <= _screen.Bounds.Top &&
                          foregroundBounds.Right >= _screen.Bounds.Right &&
                          foregroundBounds.Bottom >= _screen.Bounds.Bottom;
        }
        if (!needsRepair) return;
        NativeMethods.SetWindowPos(
            Handle,
            NativeMethods.HwndTopMost,
            Left,
            Top,
            Width,
            Height,
            NativeMethods.SwpNoActivate | NativeMethods.SwpShowWindow);
    }

    private static bool IsAbove(IntPtr candidate, IntPtr window)
    {
        for (var current = NativeMethods.GetWindow(window, NativeMethods.GwHwndPrev);
             current != IntPtr.Zero;
             current = NativeMethods.GetWindow(current, NativeMethods.GwHwndPrev))
        {
            if (current == candidate) return true;
        }
        return false;
    }

    private void PositionDock()
    {
        var targetDpi = DisplayScale.DpiFor(_screen, DeviceDpi);
        var scale = DisplayScale.For(_screen, targetDpi);
        _visualScale = scale;
        var height = (int)Math.Round(LogicalHeight * scale);
        var bottom = _preview ? _screen.WorkingArea.Bottom : _screen.Bounds.Bottom;
        Location = new Point(_screen.Bounds.Left, bottom - height);
        Size = new Size(_screen.Bounds.Width, height);
        var maximumFrameWidth = Width - (int)Math.Round(16 * scale);
        var horizontalPadding = (int)Math.Round(HorizontalPadding * 2 * scale);
        var preferredSlotWidth = (int)Math.Round(SlotWidth * scale);
        var availableSlotWidth = Math.Max(1, maximumFrameWidth - horizontalPadding) / Math.Max(1, _items.Count);
        var slotWidth = Math.Min(preferredSlotWidth, Math.Max(1, availableSlotWidth));
        var contentWidth = _items.Count * slotWidth;
        var frameWidth = Math.Min(maximumFrameWidth, contentWidth + horizontalPadding);
        var frameHeight = (int)Math.Round(42 * scale);
        if ((height - frameHeight) % 2 != 0) frameHeight--;
        _frame = new Rectangle((Width - frameWidth) / 2, (Height - frameHeight) / 2, frameWidth, frameHeight);
        var itemHeight = frameHeight - (int)Math.Round(4 * scale);
        var itemLeft = _frame.Left + (int)Math.Round(HorizontalPadding * scale);
        var itemTop = _frame.Top + (int)Math.Round(2 * scale);
        for (var index = 0; index < _items.Count; index++)
        {
            _items[index].SetLayout(
                new Rectangle(itemLeft + index * slotWidth, itemTop, slotWidth, itemHeight),
                scale);
        }
        using var path = Rounded(_frame, (int)Math.Round(14 * scale));
        var previousRegion = Region;
        Region = new Region(path);
        previousRegion?.Dispose();
        InvalidateBackgroundCache();
        Invalidate();
    }

    private void InvalidateBackgroundCache()
    {
        _backgroundCache?.Dispose();
        _backgroundCache = null;
    }

    internal void RenderBackgroundForTest(PaintEventArgs e) => OnPaintBackground(e);

    protected override void OnPaintBackground(PaintEventArgs e)
    {
        if (ClientSize.Width <= 0 || ClientSize.Height <= 0) return;
        var key = (ClientSize, _frame, _screen.Bounds, _visualScale, Bounds.Top, WallpaperSlice.Version);
        if (_backgroundCache is null || _backgroundKey != key)
        {
            var next = new Bitmap(ClientSize.Width, ClientSize.Height, PixelFormat.Format32bppPArgb);
            using (var graphics = Graphics.FromImage(next))
            {
                graphics.SmoothingMode = SmoothingMode.AntiAlias;
                WallpaperSlice.Draw(graphics, ClientRectangle, _screen.Bounds, Bounds.Top);
                DrawDockFrame(graphics);
            }
            _backgroundCache?.Dispose();
            _backgroundCache = next;
            _backgroundKey = key;
            _backgroundRenderCount++;
        }
        e.Graphics.DrawImageUnscaled(_backgroundCache, 0, 0);
    }

    private void DrawDockFrame(Graphics graphics)
    {
        if (_frame.Width <= 0 || _frame.Height <= 0) return;
        using var framePath = Rounded(_frame, (int)Math.Round(14 * _visualScale));
        using var brush = new LinearGradientBrush(_frame, Color.FromArgb(250, 38, 42, 48), Color.FromArgb(252, 24, 27, 32), LinearGradientMode.Vertical);
        graphics.FillPath(brush, framePath);
        using var outline = new Pen(Color.FromArgb(54, 208, 214, 222), Math.Max(1, _visualScale));
        graphics.DrawPath(outline, framePath);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        e.Graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
        e.Graphics.PixelOffsetMode = PixelOffsetMode.HighQuality;
        for (var index = 0; index < _items.Count; index++)
        {
            _items[index].Draw(e.Graphics);
        }
    }

    private void OnDockMouseDown(object? sender, MouseEventArgs e)
    {
        if (_pointer.HasPress) CancelPointerGesture();
        var targetIndex = _items.FindIndex(item => item.Bounds.Contains(e.Location));
        if (targetIndex < 0 || !_pointer.Press(
                targetIndex,
                e.Button,
                _items[targetIndex].IsPinned,
                e.Location,
                DockPointerMetrics.DragThreshold(Handle))) return;
        Capture = true;
    }

    private void OnDockMouseMove(object? sender, MouseEventArgs e)
    {
        if (_pointer.HasPress && _pointer.PressedButton == MouseButtons.Left)
        {
            if (_pointer.Track(e.Location) && _dragOriginalPinnedItems is null)
            {
                _dragOriginalPinnedItems = _pinnedItems.ToList();
            }
            if (_pointer.IsDragging)
            {
                var newIndex = _items.FindIndex(item => e.Location.X < item.Bounds.Right);
                if (newIndex < 0) newIndex = _items.Count - 1;

                var draggedIndex = _pointer.DraggedItemIndex;
                if (newIndex != draggedIndex && newIndex >= 0 && newIndex < _items.Count)
                {
                    var item = _items[draggedIndex];
                    if (item.IsPinned && _items[newIndex].IsPinned)
                    {
                        _items.RemoveAt(draggedIndex);
                        _items.Insert(newIndex, item);
                        
                        var pinnedOldIndex = _pinnedItems.IndexOf(item);
                        if (pinnedOldIndex >= 0)
                        {
                            _pinnedItems.RemoveAt(pinnedOldIndex);
                            var newPinnedIndex = 0;
                            for (var i = 0; i < newIndex; i++)
                            {
                                if (_items[i].IsPinned) newPinnedIndex++;
                            }
                            _pinnedItems.Insert(Math.Min(newPinnedIndex, _pinnedItems.Count), item);
                        }
                        
                        _pointer.MarkReordered(newIndex);
                        PositionDock();
                    }
                }
            }
            return;
        }

        SetHoveredItem(_items.FindIndex(item => item.Bounds.Contains(e.Location)));
    }

    private void OnDockMouseLeave(object? sender, EventArgs e)
    {
        SetHoveredItem(-1);
    }

    private void OnDockMouseUp(object? sender, MouseEventArgs e)
    {
        _finishingPointer = true;
        try
        {
        var releasedIndex = _items.FindIndex(candidate => candidate.Bounds.Contains(e.Location));
        var completion = _pointer.Complete(releasedIndex, e.Button);

        if (completion.WasReordered && _frame.Contains(e.Location))
        {
            _dragOriginalPinnedItems = null;
            var visibleOrder = _pinnedItems.Select(item => item.Name).ToArray();
            DockPinStore.Reorder(_aiHidden ? DockAiApps.MergePinOrder(_pinnedApps, visibleOrder) : visibleOrder);
        }
        else if (completion.WasDragging && !_frame.Contains(e.Location))
        {
            RestoreDragOrder();
        }
        else
        {
            _dragOriginalPinnedItems = null;
        }

        if (Capture) Capture = false;

        if (completion.WasReordered)
        {
            return;
        }
        if (completion.ActivateIndex >= 0 && completion.ActivateIndex < _items.Count)
        {
            _items[completion.ActivateIndex].ActivateOrLaunch();
        }
        else if (completion.ContextMenuIndex >= 0 && completion.ContextMenuIndex < _items.Count)
        {
            var item = _items[completion.ContextMenuIndex];
            var menu = BuildContextMenu(item);
            DisposeAfterClose(this, menu);
            _appMenu = menu;
            menu.Disposed += (_, _) =>
            {
                if (ReferenceEquals(_appMenu, menu)) _appMenu = null;
            };
            menu.Show(this, e.Location);
        }
        }
        finally
        {
            _finishingPointer = false;
            ApplyDeferredState();
        }
    }

    private void OnDockMouseCaptureChanged(object? sender, EventArgs e)
    {
        if (!Capture && !_finishingPointer) CancelPointerGesture();
    }

    private void CancelPointerGesture(bool restoreDrag = true, bool applyDeferred = true)
    {
        if (restoreDrag && _pointer.IsDragging) RestoreDragOrder();
        else _dragOriginalPinnedItems = null;
        _pointer.Cancel();
        if (Capture) Capture = false;
        if (applyDeferred && !_finishingPointer) ApplyDeferredState();
    }

    private void ApplyDeferredState()
    {
        if (_reloadPinsPending && !IsDisposed && !Disposing)
        {
            _reloadPinsPending = false;
            _deferredState = null;
            ReloadPins();
            return;
        }
        var pending = _deferredState;
        _deferredState = null;
        if (pending is { } state && !IsDisposed && !Disposing)
            ApplyDockState(state.Processes, state.Apps, state.Generation, completesCapture: false);
    }

    private void AttachItem(DockItem item)
    {
        item.ActivationFailed += message =>
        {
            if (!IsDisposed && !Disposing && IsHandleCreated)
                _toolTip.Show(message, this, new Point(item.Bounds.Left, Math.Max(0, item.Bounds.Top)), 4000);
        };
    }

    private void RequestArtwork()
    {
        if (!IsHandleCreated || IsDisposed || Disposing) return;
        foreach (var item in _items) item.RequestArtwork(this);
    }

    private void RestoreDragOrder()
    {
        var original = _dragOriginalPinnedItems;
        _dragOriginalPinnedItems = null;
        if (original is null) return;

        DockPointerOrder.Restore(_items, _pinnedItems, original, item => item.IsPinned);
        PositionDock();
    }

    private void SetHoveredItem(int next)
    {
        if (next < 0 || next >= _items.Count) next = -1;
        if (next == _hoveredItem) return;
        _hoveredItem = next;
        Cursor = next >= 0 ? Cursors.Hand : Cursors.Default;
        _toolTip.SetToolTip(this, next >= 0 ? _items[next].Name : string.Empty);

        var startedAt = Stopwatch.GetTimestamp();
        var needsAnimation = false;
        var animate = DockAnimationSettings.IsEnabled();
        foreach (var (item, index) in _items.Select((item, index) => (item, index)))
        {
            if (!item.SetHoverTarget(index == next, startedAt)) continue;
            if (!animate)
            {
                item.SnapHoverTarget(index == next);
                InvalidateDockItem(item);
            }
            else needsAnimation = true;
        }

        if (needsAnimation)
        {
            if (!_hoverAnimationTimer.Enabled) _hoverAnimationTimer.Start();
        }
        else
        {
            _hoverAnimationTimer.Stop();
        }
    }

    private void OnHoverAnimationTick(object? sender, EventArgs e)
    {
        var timestamp = Stopwatch.GetTimestamp();
        var isSettling = false;
        foreach (var item in _items)
        {
            if (item.AdvanceHover(timestamp))
            {
                InvalidateDockItem(item);
            }
            isSettling |= !item.IsHoverSettled;
        }

        if (!isSettling) _hoverAnimationTimer.Stop();
    }

    private void InvalidateDockItem(DockItem item)
    {
        var bounds = item.Bounds;
        bounds.Inflate((int)Math.Ceiling(5 * _visualScale), (int)Math.Ceiling(5 * _visualScale));
        Invalidate(bounds);
    }

    internal static ContextMenuOutsideClickMonitor DisposeAfterClose(Control dispatcher, ContextMenuStrip menu)
    {
        var outsideClickMonitor = new ContextMenuOutsideClickMonitor(dispatcher, menu);
        // A display rebuild can destroy the dispatcher before its queued menu
        // disposal runs. The menu and its outside-click hook must end with it.
        EventHandler disposeWithOwner = (_, _) => menu.Dispose();
        dispatcher.Disposed += disposeWithOwner;
        menu.Disposed += (_, _) => dispatcher.Disposed -= disposeWithOwner;
        menu.Closed += (_, _) =>
        {
            outsideClickMonitor.Dispose();
            if (dispatcher.IsDisposed || !dispatcher.IsHandleCreated) return;
            try
            {
                dispatcher.BeginInvoke(new Action(menu.Dispose));
            }
            catch (InvalidOperationException)
            {
                // The owning Dock is already shutting down.
            }
        };
        return outsideClickMonitor;
    }

    internal static ContextMenuStrip BuildContextMenu(DockItem item, Func<string, bool>? confirmQuit = null)
    {
        var menu = new DockContextMenu();
        var foregroundWindow = NativeMethods.GetForegroundWindow();
        var windows = item.OpenWindows();
        foreach (var window in windows)
        {
            var formattedTitle = FormatWindowTitle(window.Title);
            var entry = new ToolStripMenuItem(formattedTitle)
            {
                Tag = window.Handle,
                Checked = window.Handle == foregroundWindow,
                ToolTipText = window.Title
            };
            entry.Click += async (_, _) =>
            {
                if (!await item.ActivateWindowAsync(window.Window)) System.Media.SystemSounds.Exclamation.Play();
            };
            menu.Items.Add(entry);
        }
        if (windows.Count > 0) menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Open", null, (_, _) => item.ActivateOrLaunch());
        menu.Items.Add(new ToolStripSeparator());
        if (item.IsPinned)
        {
            menu.Items.Add("Remove from Dock", null, (_, _) => item.Unpin());
        }
        else if (item.CanPin)
        {
            menu.Items.Add("Pin to Dock", null, (_, _) => item.Pin());
        }
        if (item.CanClose)
        {
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("Close All Windows", null, (_, _) =>
            {
                if (!item.Close()) System.Media.SystemSounds.Exclamation.Play();
            });
        }
        var quitTarget = item.QuitTarget;
        if (quitTarget is not null && AppQuitter.IsRunning(quitTarget))
        {
            if (!item.CanClose) menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("Quit application…", null, async (_, _) =>
            {
                var result = await AppQuitter.QuitAsync(quitTarget, confirmQuit ?? ConfirmQuitApplication);
                if (result == AppQuitResult.Failed)
                {
                    MessageBox.Show($"{quitTarget.Name} could not be stopped completely. Try End task in Task Manager.",
                        "Vesper Dock", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                }
            });
        }
        return menu;
    }

    private static bool ConfirmQuitApplication(string name) =>
        MessageBox.Show($"Quit {name} completely?\n\nUnsaved changes may be lost.",
            "Quit application", MessageBoxButtons.YesNo, MessageBoxIcon.Warning,
            MessageBoxDefaultButton.Button2) == DialogResult.Yes;

    internal static string FormatWindowTitle(string title)
    {
        const int maximumLength = 72;
        var normalized = string.Join(' ', title.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        if (normalized.Length <= maximumLength) return normalized;
        return string.Concat(normalized.AsSpan(0, maximumLength - 1), "…");
    }

    private void OnPinsChanged()
    {
        if (IsDisposed || !IsHandleCreated) return;
        if (InvokeRequired)
        {
            try { BeginInvoke(new Action(ReloadPins)); }
            catch (InvalidOperationException) { }
            return;
        }
        ReloadPins();
    }

    private void ReloadPins()
    {
        if (IsDisposed) return;
        ReconcilePins(PinnedApp.Load(), _aiHidden);
    }

    private void OnDockStateTick()
    {
        if (IsDisposed) return;
        var aiHidden = AiVisibilityPreference.IsHidden();
        if (aiHidden == _aiHidden)
        {
            RefreshDockState();
            return;
        }
        ReconcilePins(_reloadPinsPending ? PinnedApp.Load() : _pinnedApps, aiHidden);
    }

    private void ReconcilePins(IReadOnlyList<PinnedApp> pins, bool aiHidden)
    {
        var visibilityChanged = aiHidden != _aiHidden;
        var visiblePins = DockAiApps.VisiblePins(pins, aiHidden);
        if (!visibilityChanged && _pointer.HasPress)
        {
            var pressed = _pointer.PressedItemIndex < _items.Count ? _items[_pointer.PressedItemIndex] : null;
            if (pressed is not null && (pressed.PinnedDefinition is not { } definition || visiblePins.Any(definition.HasSameIdentity)))
            {
                _reloadPinsPending = true;
                return;
            }
        }
        _reloadPinsPending = false;
        _deferredState = null;
        Interlocked.Increment(ref _refreshGeneration);
        CancelPointerGesture(applyDeferred: false);
        if (visibilityChanged)
        {
            _appMenu?.Close();
            if (IsHandleCreated) _toolTip.Hide(this);
        }
        _hoverAnimationTimer.Stop();
        _hoveredItem = -1;
        Cursor = Cursors.Default;
        _toolTip.SetToolTip(this, string.Empty);
        var pinnedItems = DockPinReconciler.Reconcile(_pinnedItems, visiblePins, app =>
        {
            var item = new DockItem(app, IconSize);
            AttachItem(item);
            return item;
        });
        _items.Clear();
        _pinnedItems.Clear();
        _pinnedItems.AddRange(pinnedItems);
        _aiHidden = aiHidden;
        // Keep hidden pin positions and reuse resolved definitions from surviving items.
        var visibleDefinitions = pinnedItems.ToDictionary(item => item.Name, item => item.PinnedDefinition!,
            StringComparer.OrdinalIgnoreCase);
        _pinnedApps = pins.Select(pin => visibleDefinitions.GetValueOrDefault(pin.Name) ?? pin).ToArray();
        foreach (var key in _runningItems.Keys.ToArray())
        {
            var item = _runningItems[key];
            if (!(aiHidden && item.IsRunningAiApp) && !item.MatchesAnyPin(_pinnedApps)) continue;
            item.Dispose();
            _runningItems.Remove(key);
        }
        _items.AddRange(_pinnedItems);
        _items.AddRange(_runningItems.Values);
        foreach (var item in _items) item.SnapHoverTarget(false);
        RequestArtwork();
        RefreshDockState();
        PositionDock();
    }

    private static GraphicsPath Rounded(Rectangle rectangle, int radius)
    {
        var path = new GraphicsPath(); var d = radius * 2;
        path.AddArc(rectangle.Left, rectangle.Top, d, d, 180, 90); path.AddArc(rectangle.Right - d, rectangle.Top, d, d, 270, 90);
        path.AddArc(rectangle.Right - d, rectangle.Bottom - d, d, d, 0, 90); path.AddArc(rectangle.Left, rectangle.Bottom - d, d, d, 90, 90); path.CloseFigure();
        return path;
    }

    private void RefreshDockState()
    {
        if (IsDisposed) return;
        RequestArtwork();
        if (Interlocked.CompareExchange(ref _refreshInFlight, 1, 0) != 0)
        {
            Interlocked.Exchange(ref _refreshQueued, 1);
            return;
        }

        Interlocked.Exchange(ref _refreshQueued, 0);
        var pinnedApps = _pinnedApps;
        var generation = Volatile.Read(ref _refreshGeneration);
        ThreadPool.QueueUserWorkItem(_ => CaptureDockState(pinnedApps, generation));
    }

    private void CaptureDockState(IReadOnlyList<PinnedApp> pinnedApps, int generation)
    {
        // _refreshInFlight is cleared exactly once: by ApplyDockState when marshal succeeds,
        // or here when capture/marshal fails. Avoid check-then-BeginInvoke races with dispose.
        var marshaledToUi = false;
        try
        {
            var captured = DockStateCapture.Capture(pinnedApps);
            try
            {
                BeginInvoke(new Action(() => ApplyDockState(
                    captured.PinnedProcesses,
                    captured.RunningApps,
                    generation)));
                marshaledToUi = true;
            }
            catch (ObjectDisposedException)
            {
                // Form disposed between capture and marshal.
                // ObjectDisposedException : InvalidOperationException — catch concrete first.
            }
            catch (InvalidOperationException)
            {
                // Handle already gone / not created.
            }
        }
        catch
        {
            // Capture failed; fall through to clear in-flight.
        }
        finally
        {
            if (!marshaledToUi)
            {
                Interlocked.Exchange(ref _refreshInFlight, 0);
            }
        }
    }

    private void ApplyDockState(
        IReadOnlyList<ProcessIdentity> runningProcesses,
        IReadOnlyList<RunningAppSnapshot> snapshots,
        int generation,
        bool completesCapture = true)
    {
        try
        {
            if (IsDisposed) return;
            if (generation != Volatile.Read(ref _refreshGeneration))
            {
                // Pin reload or display rebuild invalidated this snapshot; request a fresh one.
                Interlocked.Exchange(ref _refreshQueued, 1);
                return;
            }

            snapshots = DockAiApps.VisibleRunningApps(snapshots, _aiHidden);
            if (_pointer.HasPress)
            {
                var pressed = _pointer.PressedItemIndex < _items.Count ? _items[_pointer.PressedItemIndex] : null;
                var pressedRunningKey = _runningItems.FirstOrDefault(pair => ReferenceEquals(pair.Value, pressed)).Key;
                if (pressed is null || pressedRunningKey is not null && !snapshots.Any(app => app.Key.Equals(pressedRunningKey, StringComparison.OrdinalIgnoreCase)))
                {
                    _deferredState = null;
                    CancelPointerGesture(applyDeferred: false);
                }
                else
                {
                    _deferredState = (runningProcesses, snapshots, generation);
                    return;
                }
            }

            var visualChanged = false;
            foreach (var item in _pinnedItems)
            {
                visualChanged |= item.RefreshPinnedState(runningProcesses);
            }

            var layoutChanged = false;
            var currentKeys = new HashSet<string>(snapshots.Select(snapshot => snapshot.Key), StringComparer.OrdinalIgnoreCase);
            var membershipChanged = _runningItems.Keys.Any(key => !currentKeys.Contains(key)) ||
                                    snapshots.Any(snapshot => !_runningItems.ContainsKey(snapshot.Key));
            if (membershipChanged)
            {
                SetHoveredItem(-1);
            }
            foreach (var staleKey in _runningItems.Keys.Where(key => !currentKeys.Contains(key)).ToArray())
            {
                var stale = _runningItems[staleKey];
                _runningItems.Remove(staleKey);
                _items.Remove(stale);
                stale.Dispose();
                layoutChanged = true;
            }

            foreach (var snapshot in snapshots)
            {
                if (_runningItems.TryGetValue(snapshot.Key, out var existing))
                {
                    visualChanged |= existing.UpdateRunningApp(snapshot);
                    continue;
                }

                var item = new DockItem(snapshot, IconSize);
                AttachItem(item);
                _runningItems.Add(snapshot.Key, item);
                _items.Add(item);
                layoutChanged = true;
            }

            if (layoutChanged) PositionDock();
            else if (visualChanged) Invalidate();
            RequestArtwork();
        }
        catch (ObjectDisposedException)
        {
            // UI tore down after marshal; still clear in-flight in finally.
        }
        finally
        {
            if (completesCapture)
            {
            Interlocked.Exchange(ref _refreshInFlight, 0);
            if (!IsDisposed && Interlocked.Exchange(ref _refreshQueued, 0) == 1)
            {
                RefreshDockState();
            }
            }
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            Interlocked.Increment(ref _refreshGeneration);
            _deferredState = null;
            CancelPointerGesture(restoreDrag: false, applyDeferred: false);
            DockPinStore.Changed -= OnPinsChanged;
            _stateTimer.Dispose();
            _hoverAnimationTimer.Stop();
            _hoverAnimationTimer.Dispose();
            _toolTip.Dispose();
            InvalidateBackgroundCache();
            foreach (var item in _items) item.Dispose();
        }
        base.Dispose(disposing);
    }
}

internal static class WallpaperSlice
{
    private static readonly object Gate = new();
    private static Image? _wallpaper;
    private static bool _loaded;
    private static long _version = 1;
    private static int _subscribed;

    public static long Version
    {
        get
        {
            EnsureSubscribed();
            return Volatile.Read(ref _version);
        }
    }

    private static void EnsureSubscribed()
    {
        if (Interlocked.Exchange(ref _subscribed, 1) == 0)
        {
            SystemEvents.UserPreferenceChanged += OnUserPreferenceChanged;
        }
    }

    private static void OnUserPreferenceChanged(object? sender, UserPreferenceChangedEventArgs e)
    {
        if (e.Category != UserPreferenceCategory.Desktop) return;
        lock (Gate)
        {
            _wallpaper?.Dispose();
            _wallpaper = null;
            _loaded = false;
            Interlocked.Increment(ref _version);
        }
    }

    public static void Draw(Graphics graphics, Rectangle target, Rectangle screenBounds, int absoluteTop)
    {
        EnsureSubscribed();
        lock (Gate)
        {
            if (!_loaded)
            {
                _wallpaper = LoadWallpaper();
                _loaded = true;
            }
            if (_wallpaper is null)
            {
                using var fallback = new SolidBrush(Color.FromArgb(16, 18, 28));
                graphics.FillRectangle(fallback, target);
                return;
            }

            var scale = Math.Max(screenBounds.Width / (double)_wallpaper.Width, screenBounds.Height / (double)_wallpaper.Height);
            var scaledWidth = _wallpaper.Width * scale;
            var scaledHeight = _wallpaper.Height * scale;
            var cropX = (scaledWidth - screenBounds.Width) / 2d;
            var cropY = (scaledHeight - screenBounds.Height) / 2d;
            var relativeTop = absoluteTop - screenBounds.Top;
            var source = new RectangleF(
                (float)(cropX / scale),
                (float)((cropY + relativeTop) / scale),
                (float)(target.Width / scale),
                (float)(target.Height / scale));
            graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
            graphics.PixelOffsetMode = PixelOffsetMode.HighQuality;
            graphics.DrawImage(_wallpaper, target, source, GraphicsUnit.Pixel);
        }
    }

    private static Image? LoadWallpaper()
    {
        try
        {
            var path = Registry.GetValue(@"HKEY_CURRENT_USER\Control Panel\Desktop", "WallPaper", null) as string;
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return null;
            using var stream = File.OpenRead(path);
            using var source = Image.FromStream(stream);
            var displayEdge = Screen.AllScreens
                .Select(screen => Math.Max(screen.Bounds.Width, screen.Bounds.Height))
                .DefaultIfEmpty(1920)
                .Max();
            var scale = Math.Min(1d, displayEdge / (double)Math.Max(source.Width, source.Height));
            var width = Math.Max(1, (int)Math.Round(source.Width * scale));
            var height = Math.Max(1, (int)Math.Round(source.Height * scale));
            var wallpaper = new Bitmap(width, height, PixelFormat.Format32bppPArgb);
            using var graphics = Graphics.FromImage(wallpaper);
            graphics.CompositingQuality = CompositingQuality.HighQuality;
            graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
            graphics.PixelOffsetMode = PixelOffsetMode.HighQuality;
            graphics.DrawImage(source, new Rectangle(0, 0, width, height));
            return wallpaper;
        }
        catch { return null; }
    }
}

internal sealed class ContextMenuOutsideClickMonitor : IDisposable
{
    private readonly Control _dispatcher;
    private readonly ContextMenuStrip _menu;
    private readonly NativeMethods.LowLevelMouseProc _callback;
    private IntPtr _hook;
    private int _closeQueued;
    private bool _disposed;

    public ContextMenuOutsideClickMonitor(Control dispatcher, ContextMenuStrip menu)
    {
        _dispatcher = dispatcher;
        _menu = menu;
        _callback = OnMouseEvent;
        _menu.Opened += OnMenuOpened;
        _menu.Disposed += OnMenuDisposed;
    }

    private void OnMenuOpened(object? sender, EventArgs args)
    {
        if (!_disposed && _hook == IntPtr.Zero)
            _hook = NativeMethods.InstallLowLevelMouseHook(_callback);
    }

    internal static bool IsOutside(Rectangle menuBounds, Point point) =>
        !menuBounds.Contains(point);

    internal bool IsActive => _hook != IntPtr.Zero;

    internal void DismissAt(Point point)
    {
        if (!_menu.Visible || !IsOutside(_menu.Bounds, point) ||
            Interlocked.Exchange(ref _closeQueued, 1) != 0) return;
        try
        {
            _dispatcher.BeginInvoke(new Action(() =>
            {
                if (!_menu.IsDisposed && _menu.Visible)
                    _menu.Close(ToolStripDropDownCloseReason.AppClicked);
            }));
        }
        catch (InvalidOperationException) { }
    }

    private IntPtr OnMouseEvent(int code, IntPtr message, IntPtr data)
    {
        if (code >= 0 && IsMouseDown(message) && _menu.Visible)
        {
            var mouse = Marshal.PtrToStructure<NativeMethods.LowLevelMouseData>(data);
            DismissAt(new Point(mouse.Point.X, mouse.Point.Y));
        }
        return NativeMethods.CallNextHookEx(_hook, code, message, data);
    }

    private static bool IsMouseDown(IntPtr message)
    {
        var value = message.ToInt32();
        return value is NativeMethods.WmLButtonDown or
            NativeMethods.WmRButtonDown or
            NativeMethods.WmMButtonDown or
            NativeMethods.WmXButtonDown;
    }

    private void OnMenuDisposed(object? sender, EventArgs args) => Dispose();

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _menu.Opened -= OnMenuOpened;
        _menu.Disposed -= OnMenuDisposed;
        var hook = Interlocked.Exchange(ref _hook, IntPtr.Zero);
        if (hook != IntPtr.Zero) NativeMethods.UnhookWindowsHookEx(hook);
        GC.KeepAlive(_callback);
    }
}

internal static class DisplayScale
{
    public static int DpiFor(Screen screen, int fallback)
    {
        try
        {
            var center = new NativeMethods.NativePoint
            {
                X = screen.Bounds.Left + screen.Bounds.Width / 2,
                Y = screen.Bounds.Top + screen.Bounds.Height / 2
            };
            var monitor = NativeMethods.MonitorFromPoint(center, 2);
            if (monitor != IntPtr.Zero &&
                NativeMethods.GetDpiForMonitor(monitor, 0, out var dpiX, out _) == 0 &&
                dpiX >= 96)
            {
                return (int)dpiX;
            }
        }
        catch (DllNotFoundException) { }
        catch (EntryPointNotFoundException) { }
        return Math.Max(96, fallback);
    }

    public static float For(Screen screen, int dpi) =>
        Math.Max(Math.Max(1F, dpi / 96F), screen.Primary ? 1F : 1.5F);
}

internal static class DockIconNormalizer
{
    private const double RetainedMarginRatio = 0.04;
    private const int MinimumRetainedMargin = 1;
    private const int MaximumRetainedMargin = 8;

    public static Bitmap? Normalize(Image source, int size)
    {
        if (size <= 0 || source.Width <= 0 || source.Height <= 0) return null;

        using var sourceBitmap = new Bitmap(
            source.Width,
            source.Height,
            PixelFormat.Format32bppPArgb);
        using (var sourceGraphics = Graphics.FromImage(sourceBitmap))
        {
            sourceGraphics.CompositingMode = CompositingMode.SourceCopy;
            sourceGraphics.DrawImage(
                source,
                new Rectangle(0, 0, source.Width, source.Height),
                0,
                0,
                source.Width,
                source.Height,
                GraphicsUnit.Pixel);
        }

        var visible = VisibleBounds(sourceBitmap);
        if (visible.IsEmpty) return null;

        var margin = Math.Clamp(
            (int)Math.Round(Math.Min(visible.Width, visible.Height) * RetainedMarginRatio),
            MinimumRetainedMargin,
            MaximumRetainedMargin);
        var crop = Rectangle.FromLTRB(
            Math.Max(0, visible.Left - margin),
            Math.Max(0, visible.Top - margin),
            Math.Min(sourceBitmap.Width, visible.Right + margin),
            Math.Min(sourceBitmap.Height, visible.Bottom + margin));
        if (crop.Width <= 0 || crop.Height <= 0) return null;

        var scale = Math.Min((double)size / crop.Width, (double)size / crop.Height);
        var destinationWidth = Math.Max(1, (int)Math.Round(crop.Width * scale));
        var destinationHeight = Math.Max(1, (int)Math.Round(crop.Height * scale));
        var destination = new Rectangle(
            (size - destinationWidth) / 2,
            (size - destinationHeight) / 2,
            destinationWidth,
            destinationHeight);

        var result = new Bitmap(size, size, PixelFormat.Format32bppPArgb);
        using var graphics = Graphics.FromImage(result);
        graphics.CompositingMode = CompositingMode.SourceCopy;
        graphics.CompositingQuality = CompositingQuality.HighQuality;
        graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
        graphics.PixelOffsetMode = PixelOffsetMode.HighQuality;
        graphics.Clear(Color.Transparent);
        graphics.DrawImage(
            sourceBitmap,
            destination,
            crop.X,
            crop.Y,
            crop.Width,
            crop.Height,
            GraphicsUnit.Pixel);
        return result;
    }

    internal static Rectangle VisibleBounds(Bitmap image)
    {
        var bounds = Rectangle.Empty;
        for (var y = 0; y < image.Height; y++)
        {
            for (var x = 0; x < image.Width; x++)
            {
                if (image.GetPixel(x, y).A == 0) continue;
                bounds = bounds.IsEmpty
                    ? new Rectangle(x, y, 1, 1)
                    : Rectangle.Union(bounds, new Rectangle(x, y, 1, 1));
            }
        }
        return bounds;
    }
}

internal static class DockIconErrors
{
    public static bool IsExpected(Exception exception) =>
        exception is ArgumentException or ExternalException or InvalidOperationException or OutOfMemoryException;

    public static Image? TryLoad(Func<Image?> loader, string context)
    {
        try
        {
            return loader();
        }
        catch (Exception exception) when (IsExpected(exception))
        {
            Debug.WriteLine($"Could not load Dock icon for {context}: {exception.Message}");
            return null;
        }
    }
}

internal static class DockIconHandle
{
    public static Image? Copy(
        IntPtr iconHandle,
        int size,
        bool ownsHandle,
        Func<IntPtr, Icon>? decoder = null)
    {
        var ownedCopy = IntPtr.Zero;
        try
        {
            if (iconHandle == IntPtr.Zero || size <= 0) return null;

            if (!ownsHandle)
            {
                ownedCopy = NativeMethods.CopyIcon(iconHandle);
                if (ownedCopy == IntPtr.Zero) return null;
                iconHandle = ownedCopy;
            }

            var decode = decoder ?? (handle => Icon.FromHandle(handle));
            using var icon = decode(iconHandle);
            using var bitmap = icon.ToBitmap();
            return new Bitmap(bitmap, new Size(size, size));
        }
        catch (Exception exception) when (DockIconErrors.IsExpected(exception))
        {
            Debug.WriteLine($"Could not decode Dock icon handle: {exception.Message}");
            return null;
        }
        finally
        {
            if (ownedCopy != IntPtr.Zero)
            {
                NativeMethods.DestroyIcon(ownedCopy);
            }
            else if (ownsHandle && iconHandle != IntPtr.Zero)
            {
                NativeMethods.DestroyIcon(iconHandle);
            }
        }
    }
}

internal sealed class DockItem : IDisposable
{
    private readonly PinnedApp? _pinnedApp;
    private RunningApp? _runningApp;
    private Image? _icon;
    private readonly object _iconGate = new();
    private readonly Func<Image?>? _loadIcon;
    private readonly string? _iconKey;
    private IDisposable? _iconRequest;
    private Image? _pendingIcon;
    private bool _disposed;
    private bool _activationBusy;
    private readonly CancellationTokenSource _activationLifetime = new();
    internal event Action<string>? ActivationFailed;
    private readonly DockHoverAnimation _hoverAnimation = new();
    private float _visualScale = 1F;
    private bool _running;
    private Font? _fallbackFont;
    private float _fallbackFontSizePx;

    public DockItem(PinnedApp app, int iconSize)
        : this(app, (Image?)null)
    {
        _iconKey = $"pin|{app.Name}|{app.AppId}|{app.ExecutablePath}|{app.Shortcut}|{iconSize * 3}";
        _loadIcon = () => DockIconErrors.TryLoad(() => app.LoadIcon(iconSize * 3), app.Name);
    }

    internal DockItem(PinnedApp app, Image? icon)
    {
        _pinnedApp = app;
        _icon = icon;
    }

    public DockItem(RunningAppSnapshot app, int iconSize)
    {
        _runningApp = new RunningApp(app);
        var iconApp = new RunningApp(app);
        _iconKey = $"running|{app.Key}|{app.ExecutablePath}|{app.AppUserModelId}|{iconSize * 3}";
        _loadIcon = () => DockIconErrors.TryLoad(() => iconApp.LoadIcon(iconSize * 3), app.Name);
        _running = true;
    }

    internal void RequestArtwork(Control owner, DockIconLoader? loader = null)
    {
        lock (_iconGate)
        {
            if (_disposed || _icon is not null || _iconRequest is not null ||
                _loadIcon is null || _iconKey is null || !owner.IsHandleCreated) return;
            _iconRequest = (loader ?? DockIconLoader.Shared).Request(_iconKey, _loadIcon, image =>
            {
                lock (_iconGate)
                {
                    if (_disposed) { image?.Dispose(); return; }
                    _pendingIcon?.Dispose();
                    _pendingIcon = image;
                    try
                    {
                        owner.BeginInvoke(new Action(() =>
                        {
                            lock (_iconGate)
                            {
                                if (_disposed) return;
                                _icon?.Dispose();
                                _icon = _pendingIcon;
                                _pendingIcon = null;
                                _iconRequest?.Dispose();
                                _iconRequest = null;
                            }
                            owner.Invalidate(Bounds);
                        }));
                    }
                    catch (InvalidOperationException)
                    {
                        _pendingIcon?.Dispose();
                        _pendingIcon = null;
                        _iconRequest?.Dispose();
                        _iconRequest = null;
                    }
                }
            });
        }
    }

    public string Name => _pinnedApp?.Name ?? _runningApp?.Name ?? string.Empty;
    public Rectangle Bounds { get; private set; }
    public bool IsRunning => _running;
    public bool IsPinned => _pinnedApp is not null;
    internal PinnedApp? PinnedDefinition => _pinnedApp;
    internal bool IsRunningAiApp => _runningApp is { } app &&
        DockAiApps.Matches(app.ProcessName, app.ExecutablePath, app.AppUserModelId);
    internal bool MatchesAnyPin(IReadOnlyList<PinnedApp> pins) =>
        _runningApp is { } app && RunningAppSnapshot.IsPinnedProcess(
            pins, new ProcessIdentity(app.ProcessName, app.ExecutablePath, app.AppUserModelId));
    public bool CanPin => _runningApp is { CanPin: true };
    public bool CanClose => _pinnedApp?.HasClosableWindows() ?? _runningApp?.HasClosableWindows() ?? false;
    internal AppQuitTarget? QuitTarget => _pinnedApp is { } pin
        ? new AppQuitTarget(pin.Name, pin.ProcessNames, pin.ExpectedExecutablePath,
            pin.AppId?.Contains('!') == true ? pin.AppId : null)
        : _runningApp is { } app
            ? new AppQuitTarget(app.Name, [app.ProcessName], app.ExecutablePath, app.AppUserModelId)
            : null;
    public float HoverProgress => _hoverAnimation.Progress;
    public bool IsHoverSettled => _hoverAnimation.IsSettled;

    public IReadOnlyList<DockWindowTarget> OpenWindows()
    {
        var windows = _pinnedApp is not null
            ? _pinnedApp.OpenWindowDescriptors()
            : _runningApp?.WindowDescriptors() ?? [];
        return windows
            .Where(MacMakeover.Shell.AppWindowActivation.IsCurrent)
            .DistinctBy(window => window.Handle)
            .Select(window => new DockWindowTarget(
                window,
                WindowTitleOrFallback(window.Handle),
                NativeMethods.IsIconic(window.Handle)))
            .ToArray();
    }

    public async Task<bool> ActivateWindowAsync(MacMakeover.Shell.AppWindow window)
    {
        var result = await MacMakeover.Shell.AppWindowActivation.ActivateWindowsAsync([window], Name, _activationLifetime.Token);
        if (!result.Succeeded && !_disposed) ActivationFailed?.Invoke($"Could not bring {Name} forward. Try Alt+Tab.");
        return result.Succeeded;
    }

    private string WindowTitleOrFallback(IntPtr window)
    {
        var title = RunningAppSnapshot.WindowTitle(window);
        return string.IsNullOrWhiteSpace(title) ? $"{Name} window" : title;
    }

    public bool RefreshPinnedState(IReadOnlyList<ProcessIdentity> processes)
    {
        if (_pinnedApp is null) return false;
        var running = _pinnedApp.IsRunning(processes);
        if (running == _running) return false;
        _running = running;
        return true;
    }

    public bool UpdateRunningApp(RunningAppSnapshot snapshot)
    {
        if (_runningApp is null) return false;
        return _runningApp.Update(snapshot);
    }

    public void SetLayout(Rectangle bounds, float visualScale)
    {
        Bounds = bounds;
        _visualScale = visualScale;
    }

    public bool SetHoverTarget(bool hovered, long timestamp) =>
        _hoverAnimation.SetTarget(hovered, timestamp);

    public bool AdvanceHover(long timestamp) => _hoverAnimation.Advance(timestamp);

    public void SnapHoverTarget(bool hovered) => _hoverAnimation.Snap(hovered);

    public async void ActivateOrLaunch()
    {
        if (_disposed || _activationBusy) return;
        _activationBusy = true;
        try
        {
            var result = _pinnedApp is not null
                ? await _pinnedApp.ActivateOrLaunchAsync(_activationLifetime.Token)
                : _runningApp is not null ? await _runningApp.ActivateAsync(_activationLifetime.Token) : null;
            if (result is { Succeeded: false } && !_disposed)
                ActivationFailed?.Invoke($"Could not bring {Name} forward. Try Alt+Tab.");
        }
        catch (Exception exception)
        {
            Debug.WriteLine($"Dock activation failed: {exception}");
            if (!_disposed) ActivationFailed?.Invoke($"Could not open {Name}. Try the Windows tray.");
        }
        finally { _activationBusy = false; }
    }

    public bool Close()
    {
        return _pinnedApp is not null ? _pinnedApp.Close() : _runningApp?.Close() ?? false;
    }

    public void Pin()
    {
        if (_runningApp is not null) DockPinStore.Pin(_runningApp);
    }

    public void Unpin()
    {
        if (_pinnedApp is not null) DockPinStore.Unpin(_pinnedApp);
    }

    public void Draw(Graphics graphics)
    {
        var scale = _visualScale;
        var hoverProgress = _hoverAnimation.Progress;
        if (_icon != null)
        {
            var preferredSize = (int)Math.Round((28 + 3 * hoverProgress) * scale);
            var size = Math.Max(4, Math.Min(preferredSize, Bounds.Width - (int)Math.Round(6 * scale)));
            var x = Bounds.Left + (Bounds.Width - size) / 2;
            var y = Bounds.Top + (Bounds.Height - size) / 2 - (int)Math.Round((2 + 2 * hoverProgress) * scale);
            graphics.DrawImage(_icon, new Rectangle(x, y, size, size));
        }
        else
        {
            var size = Math.Max(4, Math.Min((int)Math.Round((28 + 3 * hoverProgress) * scale), Bounds.Width - (int)Math.Round(6 * scale)));
            var x = Bounds.Left + (Bounds.Width - size) / 2;
            var y = Bounds.Top + (Bounds.Height - size) / 2 - (int)Math.Round((2 + 2 * hoverProgress) * scale);
            using var tile = new SolidBrush(Color.FromArgb(255, 57, 66, 78));
            graphics.FillEllipse(tile, x, y, size, size);
            var fallbackFont = GetFallbackFont(scale);
            TextRenderer.DrawText(graphics, string.Concat(Name.Where(char.IsLetter).Take(2)).ToUpperInvariant(), fallbackFont, new Rectangle(x, y, size, size), Color.White, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
        }
        if (_running)
        {
            var dot = (int)Math.Round(3 * scale);
            using var brush = new SolidBrush(Color.FromArgb(225, 207, 221, 233));
            graphics.FillEllipse(
                brush,
                Bounds.Left + (Bounds.Width - dot) / 2,
                Bounds.Bottom - (int)Math.Round(5 * scale),
                dot,
                dot);
        }
    }

    private Font GetFallbackFont(float scale)
    {
        var pixelSize = Math.Max(6F, 9.5F * scale);
        if (_fallbackFont is null || Math.Abs(_fallbackFontSizePx - pixelSize) > 0.05F)
        {
            _fallbackFont?.Dispose();
            _fallbackFont = new Font("Segoe UI Semibold", pixelSize, FontStyle.Bold, GraphicsUnit.Pixel);
            _fallbackFontSizePx = pixelSize;
        }
        return _fallbackFont;
    }

    public void Dispose()
    {
        lock (_iconGate)
        {
            if (_disposed) return;
            _disposed = true;
            _activationLifetime.Cancel();
            _iconRequest?.Dispose();
            _iconRequest = null;
            _pendingIcon?.Dispose();
            _pendingIcon = null;
            _icon?.Dispose();
            _icon = null;
            _fallbackFont?.Dispose();
            _fallbackFont = null;
            ActivationFailed = null;
        }
    }
}

internal sealed record DockWindowTarget(
    MacMakeover.Shell.AppWindow Window,
    string Title,
    bool IsMinimized)
{
    internal IntPtr Handle => Window.Handle;
}

internal sealed record ProcessIdentity(
    string ProcessName,
    string? ExecutablePath,
    string? AppUserModelId = null);

internal static class ProcessIdentityReader
{
    public static ProcessIdentity? TryRead(Process process)
    {
        try
        {
            var processName = process.ProcessName;
            var executablePath = TryGetExecutablePath(process);
            return string.IsNullOrWhiteSpace(processName)
                ? null
                : new ProcessIdentity(processName, executablePath, TryGetApplicationUserModelId(process, executablePath));
        }
        catch (System.ComponentModel.Win32Exception) { }
        catch (ArgumentException) { }
        catch (InvalidOperationException) { }
        return null;
    }

    public static string? TryGetExecutablePath(Process process)
    {
        var path = ProcessExecutablePath.TryRead(process);
        if (!string.IsNullOrWhiteSpace(path)) return path;
        try { return process.MainModule?.FileName; }
        catch (System.ComponentModel.Win32Exception) { }
        catch (ArgumentException) { }
        catch (InvalidOperationException) { }
        catch (NotSupportedException) { }
        return null;
    }

    private static string? TryGetApplicationUserModelId(Process process, string? executablePath)
    {
        // Packaged apps live under WindowsApps. Avoid an extra process query for ordinary Win32 apps.
        if (string.IsNullOrWhiteSpace(executablePath) ||
            executablePath.IndexOf("\\WindowsApps\\", StringComparison.OrdinalIgnoreCase) < 0) return null;

        try
        {
            uint length = 0;
            const int ErrorInsufficientBuffer = 122;
            var result = NativeMethods.GetApplicationUserModelId(process.Handle, ref length, null);
            if (result != ErrorInsufficientBuffer || length is 0 or > 1024) return null;

            var value = new StringBuilder((int)length);
            result = NativeMethods.GetApplicationUserModelId(process.Handle, ref length, value);
            return result == 0 && value.Length > 0 ? value.ToString() : null;
        }
        catch (System.ComponentModel.Win32Exception) { }
        catch (ArgumentException) { }
        catch (InvalidOperationException) { }
        return null;
    }

    public static string? NormalizeExecutablePath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        var candidate = Environment.ExpandEnvironmentVariables(path.Trim().Trim('"'));
        try { return Path.GetFullPath(candidate); }
        catch (ArgumentException) { return candidate; }
        catch (IOException) { return candidate; }
        catch (NotSupportedException) { return candidate; }
    }
}

internal sealed record RunningAppSnapshot(
    string Key,
    string Name,
    string ProcessName,
    string? ExecutablePath,
    IntPtr[] Windows,
    string? AppUserModelId = null,
    MacMakeover.Shell.AppWindow[]? WindowDescriptors = null)
{
    private static readonly HashSet<string> ExcludedProcesses = new(StringComparer.OrdinalIgnoreCase)
    {
        "MacMakeover.Dock", "MacMakeover.MenuBar", "MacMakeover.MenuHost",
        "ShellExperienceHost", "StartMenuExperienceHost", "SearchHost", "TextInputHost",
        "LockApp", "LogonUI", "OpenWith"
    };

    public static IReadOnlyList<RunningAppSnapshot> Capture(IReadOnlyList<PinnedApp> pinnedApps) =>
        Capture(pinnedApps, knownProcessIdentities: null);

    internal static IReadOnlyList<RunningAppSnapshot> Capture(
        IReadOnlyList<PinnedApp> pinnedApps,
        IReadOnlyDictionary<uint, ProcessIdentity>? knownProcessIdentities)
    {
        var groups = new Dictionary<string, RunningAppAccumulator>(StringComparer.OrdinalIgnoreCase);
        var processIdentityCache = knownProcessIdentities is null
            ? new Dictionary<uint, ProcessIdentity?>()
            : knownProcessIdentities.ToDictionary(
                entry => entry.Key,
                entry => (ProcessIdentity?)entry.Value);
        NativeMethods.EnumWindows((window, _) =>
        {
            if (!IsTaskbarWindow(window)) return true;
            NativeMethods.GetWindowThreadProcessId(window, out var processId);
            if (processId == 0 || processId == Environment.ProcessId) return true;

            ProcessIdentity? identity;
            if (!processIdentityCache.TryGetValue(processId, out identity))
            {
                try
                {
                    using var process = Process.GetProcessById((int)processId);
                    identity = ProcessIdentityReader.TryRead(process);
                }
                catch (ArgumentException) { }
                catch (InvalidOperationException) { }
                processIdentityCache[processId] = identity;
            }
            if (identity is null) return true;

            var processName = identity.ProcessName;
            var executablePath = identity.ExecutablePath;
            if (ExcludedProcesses.Contains(processName) || IsPinnedProcess(pinnedApps, identity)) return true;

            var title = WindowTitle(window);
            var name = DisplayName(processName, executablePath, title);
            // ApplicationFrameHost can own several unrelated packaged apps at once.
            // Keep each titled surface distinct, then remove duplicate host entries
            // when the app also exposes its concrete process below.
            var key = processName.Equals("ApplicationFrameHost", StringComparison.OrdinalIgnoreCase)
                ? $"{processName}:{title}"
                : ProcessIdentityReader.NormalizeExecutablePath(executablePath) ?? processName;
            if (!groups.TryGetValue(key, out var group))
            {
                group = new RunningAppAccumulator(key, name, processName, executablePath, identity.AppUserModelId);
                groups.Add(key, group);
            }
            group.Windows.Add(window);
            group.WindowDescriptors.Add(new(window, processId, title, NativeMethods.IsIconic(window)));
            return true;
        }, IntPtr.Zero);

        var concreteNames = groups.Values
            .Where(group => !group.ProcessName.Equals("ApplicationFrameHost", StringComparison.OrdinalIgnoreCase))
            .Select(group => group.Name)
            .ToHashSet(StringComparer.CurrentCultureIgnoreCase);
        return groups.Values
            .Where(group => !group.ProcessName.Equals("ApplicationFrameHost", StringComparison.OrdinalIgnoreCase) ||
                            !concreteNames.Contains(group.Name))
            .OrderBy(group => group.Name, StringComparer.CurrentCultureIgnoreCase)
            .Select(group => new RunningAppSnapshot(
                group.Key,
                group.Name,
                group.ProcessName,
                group.ExecutablePath,
                group.Windows.ToArray(),
                group.AppUserModelId,
                group.WindowDescriptors.ToArray()))
            .ToArray();
    }

    internal static bool IsPinnedProcess(
        IReadOnlyList<PinnedApp> pinnedApps,
        string processName,
        string? executablePath) =>
        pinnedApps.Any(app => app.MatchesProcess(processName, executablePath));

    internal static bool IsPinnedProcess(IReadOnlyList<PinnedApp> pinnedApps, ProcessIdentity process) =>
        pinnedApps.Any(app => app.MatchesProcess(process));

    internal static bool IsTaskbarWindow(IntPtr window)
    {
        if (window == IntPtr.Zero || !NativeMethods.IsWindowVisible(window)) return false;
        var extendedStyle = NativeMethods.GetWindowLongPtr(window, NativeMethods.GwlExStyle).ToInt64();
        if ((extendedStyle & NativeMethods.WsExToolWindow) != 0) return false;
        if (NativeMethods.GetWindow(window, NativeMethods.GwOwner) != IntPtr.Zero &&
            (extendedStyle & NativeMethods.WsExAppWindow) == 0) return false;
        if (NativeMethods.DwmGetWindowAttribute(window, NativeMethods.DwmwaCloaked, out var cloaked, sizeof(int)) == 0 && cloaked != 0) return false;
        return !string.IsNullOrWhiteSpace(WindowTitle(window));
    }

    internal static string WindowClass(IntPtr window)
    {
        var className = new StringBuilder(256);
        return NativeMethods.GetClassName(window, className, className.Capacity) > 0
            ? className.ToString()
            : string.Empty;
    }

    internal static string WindowTitle(IntPtr window)
    {
        var length = NativeMethods.GetWindowTextLength(window);
        if (length <= 0) return string.Empty;
        var title = new StringBuilder(length + 1);
        NativeMethods.GetWindowText(window, title, title.Capacity);
        return title.ToString().Trim();
    }

    private static readonly object VersionCacheGate = new();
    private static readonly Dictionary<string, (string Identity, string? Name)> VersionNameCache =
        new(StringComparer.OrdinalIgnoreCase);

    private static string? TryReadExecutableDisplayName(string executablePath)
    {
        string identity;
        try
        {
            var info = new FileInfo(executablePath);
            if (!info.Exists) return null;
            identity = $"{info.Length}|{info.LastWriteTimeUtc.Ticks}";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or System.Security.SecurityException)
        {
            return null;
        }

        lock (VersionCacheGate)
        {
            if (VersionNameCache.TryGetValue(executablePath, out var cached) &&
                cached.Identity == identity)
            {
                return cached.Name;
            }
        }

        string? resolved = null;
        try
        {
            var version = FileVersionInfo.GetVersionInfo(executablePath);
            if (!string.IsNullOrWhiteSpace(version.FileDescription))
            {
                var description = version.FileDescription.Trim();
                resolved = description.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
                    ? Path.GetFileNameWithoutExtension(description)
                    : description;
            }
            else if (!string.IsNullOrWhiteSpace(version.ProductName))
            {
                resolved = version.ProductName.Trim();
            }
        }
        catch (FileNotFoundException) { }
        catch (System.ComponentModel.Win32Exception) { }

        lock (VersionCacheGate)
        {
            if (VersionNameCache.Count >= 128 && !VersionNameCache.ContainsKey(executablePath))
            {
                VersionNameCache.Clear();
            }
            VersionNameCache[executablePath] = (identity, resolved);
        }
        return resolved;
    }

    private static string DisplayName(string processName, string? executablePath, string title)
    {
        var knownName = processName.ToLowerInvariant() switch
        {
            "msedge" => "Microsoft Edge",
            "notepad" => "Notepad",
            "mspaint" => "Paint",
            "snippingtool" => "Snipping Tool",
            "systemsettings" => "Settings",
            "applicationframehost" => string.IsNullOrWhiteSpace(title) ? "Windows App" : title,
            _ => null
        };
        if (knownName is not null) return knownName;

        if (!string.IsNullOrWhiteSpace(executablePath))
        {
            var versionName = TryReadExecutableDisplayName(executablePath);
            if (!string.IsNullOrWhiteSpace(versionName)) return versionName;
        }
        return string.IsNullOrWhiteSpace(title) ? processName : title;
    }

    private sealed class RunningAppAccumulator(
        string key,
        string name,
        string processName,
        string? executablePath,
        string? appUserModelId)
    {
        public string Key { get; } = key;
        public string Name { get; } = name;
        public string ProcessName { get; } = processName;
        public string? ExecutablePath { get; } = executablePath;
        public string? AppUserModelId { get; } = appUserModelId;
        public List<IntPtr> Windows { get; } = [];
        public List<MacMakeover.Shell.AppWindow> WindowDescriptors { get; } = [];
    }
}

internal sealed class RunningApp
{
    private const int IconMessageTimeoutMilliseconds = 100;
    private const int IconLookupBudgetMilliseconds = 250;
    private IntPtr[] _windows;
    private MacMakeover.Shell.AppWindow[] _windowDescriptors;

    public RunningApp(RunningAppSnapshot snapshot)
    {
        Name = snapshot.Name;
        ProcessName = snapshot.ProcessName;
        ExecutablePath = snapshot.ExecutablePath;
        AppUserModelId = snapshot.AppUserModelId;
        _windows = snapshot.Windows;
        _windowDescriptors = CaptureDescriptors(snapshot);
    }

    public string Name { get; private set; }
    public string ProcessName { get; }
    public string? ExecutablePath { get; }
    public string? AppUserModelId { get; private set; }
    public bool CanPin =>
        !ProcessName.Equals("ApplicationFrameHost", StringComparison.OrdinalIgnoreCase) &&
        (!string.IsNullOrWhiteSpace(AppUserModelId) ||
         !string.IsNullOrWhiteSpace(ExecutablePath) && File.Exists(ExecutablePath));
    public bool HasClosableWindows() => _windows.Any(NativeMethods.IsWindow);

    internal IntPtr[] WindowHandles() =>
        _windows.Where(NativeMethods.IsWindow).ToArray();

    internal MacMakeover.Shell.AppWindow[] WindowDescriptors() =>
        _windowDescriptors.Where(MacMakeover.Shell.AppWindowActivation.IsCurrent).ToArray();

    private static MacMakeover.Shell.AppWindow[] CaptureDescriptors(RunningAppSnapshot snapshot) =>
        snapshot.WindowDescriptors ?? snapshot.Windows.Select(MacMakeover.Shell.NativeAppWindowBackend.CaptureWindow)
            .Where(window => window is not null).Select(window => window!).ToArray();

    public bool Update(RunningAppSnapshot snapshot)
    {
        var changed = !string.Equals(Name, snapshot.Name, StringComparison.Ordinal) ||
                      !string.Equals(AppUserModelId, snapshot.AppUserModelId, StringComparison.Ordinal) ||
                      !_windows.SequenceEqual(snapshot.Windows);
        Name = snapshot.Name;
        AppUserModelId = snapshot.AppUserModelId;
        _windows = snapshot.Windows;
        _windowDescriptors = CaptureDescriptors(snapshot);
        return changed;
    }

    public Task<MacMakeover.Shell.ActivationResult> ActivateAsync(CancellationToken cancellationToken = default) =>
        // Snapshot handles keep legacy ApplicationFrameHost items separate even when their
        // snapshot lacks a package identity. Every handle is revalidated before activation.
        ProcessName.Equals("ApplicationFrameHost", StringComparison.OrdinalIgnoreCase) && string.IsNullOrWhiteSpace(AppUserModelId)
            ? MacMakeover.Shell.AppWindowActivation.ActivateWindowsAsync(_windowDescriptors, Name, cancellationToken)
            : MacMakeover.Shell.AppWindowActivation.ActivateAsync(new(Name, [ProcessName], ExecutablePath, AppUserModelId,
                ProcessName.Equals("explorer", StringComparison.OrdinalIgnoreCase)), cancellationToken: cancellationToken);

    public bool Close()
    {
        var succeeded = false;
        foreach (var window in _windows.Where(NativeMethods.IsWindow))
        {
            succeeded |= NativeMethods.PostMessage(window, NativeMethods.WmClose, IntPtr.Zero, IntPtr.Zero);
        }
        return succeeded;
    }

    public Image? LoadIcon(int size)
    {
        if (!string.IsNullOrWhiteSpace(ExecutablePath) && File.Exists(ExecutablePath))
        {
            var fileIcon = DockIconErrors.TryLoad(
                () => PinnedApp.LoadFileIcon(ExecutablePath, size),
                Name);
            if (fileIcon is not null) return fileIcon;
        }

        var deadline = IconLookupDeadline();
        foreach (var window in _windows)
        {
            if (RemainingIconTimeout(deadline) == 0) break;
            if (window == IntPtr.Zero || !NativeMethods.IsWindow(window)) continue;

            var icon = TryLoadMessageIcon(window, NativeMethods.IconBig, size, deadline);
            if (icon is not null) return icon;
            icon = TryLoadMessageIcon(window, NativeMethods.IconSmall2, size, deadline);
            if (icon is not null) return icon;

            try
            {
                icon = DockIconHandle.Copy(
                    NativeMethods.GetClassLongPtr(window, NativeMethods.GclpHIcon),
                    size,
                    ownsHandle: false);
            }
            catch (Exception exception) when (DockIconErrors.IsExpected(exception))
            {
                Debug.WriteLine($"Could not read Dock class icon for {Name}: {exception.Message}");
                icon = null;
            }
            if (icon is not null) return icon;
        }
        return null;
    }

    private static Image? TryLoadMessageIcon(IntPtr window, int iconType, int size, long deadline)
    {
        var timeout = RemainingIconTimeout(deadline);
        if (timeout == 0 || !NativeMethods.TrySendMessageTimeout(
                window,
                NativeMethods.WmGetIcon,
                new IntPtr(iconType),
                IntPtr.Zero,
                timeout,
                out var iconHandle))
        {
            return null;
        }

        return DockIconHandle.Copy(iconHandle, size, ownsHandle: false);
    }

    private static long IconLookupDeadline()
    {
        var budgetTicks = Math.Max(
            1L,
            (long)Math.Ceiling(Stopwatch.Frequency * (IconLookupBudgetMilliseconds / 1000D)));
        return Stopwatch.GetTimestamp() + budgetTicks;
    }

    private static uint RemainingIconTimeout(long deadline)
    {
        var remainingTicks = deadline - Stopwatch.GetTimestamp();
        if (remainingTicks <= 0) return 0;
        var milliseconds = (long)Math.Ceiling(remainingTicks * 1000D / Stopwatch.Frequency);
        return (uint)Math.Clamp(milliseconds, 1L, IconMessageTimeoutMilliseconds);
    }
}

internal sealed class DockPinState
{
    public List<UserDockPin> Added { get; init; } = [];
    public List<string> Removed { get; init; } = [];
    public List<string> Order { get; init; } = [];
}

internal sealed record UserDockPin(
    string Name,
    string ProcessName,
    string? ExecutablePath,
    string? AppId = null);

internal static class DockPinStore
{
    private static readonly object Sync = new();
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        WriteIndented = true
    };
    private static string StatePath =>
        Environment.GetEnvironmentVariable("MACMAKEOVER_DOCK_PIN_STATE") ??
        Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "MacMakeover",
            "config",
            "dock-pins.json");

    public static event Action? Changed;

    public static DockPinState Load()
    {
        lock (Sync)
        {
            if (!File.Exists(StatePath)) return new DockPinState();
            try
            {
                return JsonSerializer.Deserialize<DockPinState>(File.ReadAllText(StatePath), JsonOptions)
                       ?? new DockPinState();
            }
            catch (JsonException)
            {
                return new DockPinState();
            }
            catch (IOException)
            {
                return new DockPinState();
            }
            catch (UnauthorizedAccessException)
            {
                return new DockPinState();
            }
        }
    }

    private static bool TryLoadForMutation(out DockPinState state)
    {
        var path = StatePath;
        if (!File.Exists(path))
        {
            state = new DockPinState();
            return true;
        }
        try
        {
            state = JsonSerializer.Deserialize<DockPinState>(File.ReadAllText(path), JsonOptions)
                    ?? new DockPinState();
            return true;
        }
        catch (JsonException)
        {
            try
            {
                var backupPath = $"{path}.corrupt.{DateTime.UtcNow:yyyyMMddHHmmss}";
                File.Move(path, backupPath, overwrite: true);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            state = new DockPinState();
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            System.Diagnostics.Debug.WriteLine("Aborted Dock pin mutation because existing state could not be read: " + ex.Message);
            state = new DockPinState();
            return false;
        }
    }

    public static void Pin(RunningApp app)
    {
        if (!app.CanPin ||
            string.IsNullOrWhiteSpace(app.ExecutablePath) &&
            string.IsNullOrWhiteSpace(app.AppUserModelId)) return;
        lock (Sync)
        {
            if (!TryLoadForMutation(out var state)) return;
            state.Removed.RemoveAll(name => name.Equals(app.Name, StringComparison.OrdinalIgnoreCase));
            state.Added.RemoveAll(pin =>
                pin.Name.Equals(app.Name, StringComparison.OrdinalIgnoreCase) ||
                !string.IsNullOrWhiteSpace(app.ExecutablePath) &&
                string.Equals(pin.ExecutablePath, app.ExecutablePath, StringComparison.OrdinalIgnoreCase) ||
                !string.IsNullOrWhiteSpace(app.AppUserModelId) &&
                string.Equals(pin.AppId, app.AppUserModelId, StringComparison.OrdinalIgnoreCase));
            state.Added.Add(new UserDockPin(app.Name, app.ProcessName, app.ExecutablePath, app.AppUserModelId));
            Save(state);
        }
        Changed?.Invoke();
    }

    public static void Unpin(PinnedApp app)
    {
        lock (Sync)
        {
            if (!TryLoadForMutation(out var state)) return;
            state.Added.RemoveAll(pin => pin.Name.Equals(app.Name, StringComparison.OrdinalIgnoreCase));
            if (!state.Removed.Contains(app.Name, StringComparer.OrdinalIgnoreCase))
            {
                state.Removed.Add(app.Name);
            }
            Save(state);
        }
        Changed?.Invoke();
    }

    public static void Reorder(IEnumerable<string> orderedNames)
    {
        lock (Sync)
        {
            if (!TryLoadForMutation(out var state)) return;
            state.Order.Clear();
            state.Order.AddRange(orderedNames);
            Save(state);
        }
        Changed?.Invoke();
    }

    internal static bool CorruptionSafetySelfTest()
    {
        var previousEnv = Environment.GetEnvironmentVariable("MACMAKEOVER_DOCK_PIN_STATE");
        var root = Path.Combine(Path.GetTempPath(), "MacMakeover.DockPins." + Guid.NewGuid().ToString("N"));
        var testPath = Path.Combine(root, "dock-pins.json");
        try
        {
            Directory.CreateDirectory(root);
            Environment.SetEnvironmentVariable("MACMAKEOVER_DOCK_PIN_STATE", testPath);

            // 1. Corrupt JSON is quarantined to *.corrupt.* rather than silently destroyed.
            const string corruptJson = "{not-valid-json";
            File.WriteAllText(testPath, corruptJson);
            Reorder(["Cursor", "Explorer"]);
            var corruptBackups = Directory.GetFiles(root, "dock-pins.json.corrupt.*");
            if (corruptBackups.Length != 1 || File.ReadAllText(corruptBackups[0]) != corruptJson) return false;

            // 2. Unreadable locked pin file aborts mutation and preserves existing valid JSON.
            var existing = Load();
            if (!existing.Order.SequenceEqual(["Cursor", "Explorer"])) return false;
            var snapshotBeforeLock = File.ReadAllText(testPath);
            using (var exclusive = new FileStream(testPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                Reorder(["ShouldNotOverwrite"]);
            }
            return File.ReadAllText(testPath) == snapshotBeforeLock;
        }
        catch
        {
            return false;
        }
        finally
        {
            Environment.SetEnvironmentVariable("MACMAKEOVER_DOCK_PIN_STATE", previousEnv);
            try { Directory.Delete(root, recursive: true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    private static void Save(DockPinState state)
    {
        var statePath = StatePath;
        var directory = Path.GetDirectoryName(statePath);
        if (string.IsNullOrWhiteSpace(directory)) directory = ".";
        // Preview and production Dock instances intentionally have different mutexes,
        // so their temporary files must not collide while both persist pin changes.
        var temporaryPath = statePath + "." + Environment.ProcessId + ".tmp";
        try
        {
            Directory.CreateDirectory(directory);
            File.WriteAllText(temporaryPath, JsonSerializer.Serialize(state, JsonOptions));
            File.Move(temporaryPath, statePath, true);
        }
        catch (IOException exception)
        {
            System.Diagnostics.Debug.WriteLine("Could not save Dock pin state: " + exception.Message);
            try { if (File.Exists(temporaryPath)) File.Delete(temporaryPath); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
        catch (UnauthorizedAccessException exception)
        {
            System.Diagnostics.Debug.WriteLine("Could not save Dock pin state: " + exception.Message);
            try { if (File.Exists(temporaryPath)) File.Delete(temporaryPath); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }
}

internal sealed class PinnedApp
{
    private static readonly Dictionary<string, string[]> Processes = new(StringComparer.OrdinalIgnoreCase)
    {
        ["File Explorer"] = ["explorer"], ["Outlook"] = ["olk"], ["Outlook (classic)"] = ["outlook"],
        ["Microsoft Teams"] = ["ms-teams"], ["ChatGPT"] = ["ChatGPT"], ["Claude"] = ["Claude"],
        ["Brave"] = ["brave"], ["Firefox"] = ["firefox"], ["Google Chrome"] = ["chrome"], ["Cursor"] = ["Cursor"],
        ["Sublime Text"] = ["sublime_text"], ["JetBrains Rider 2026.1.1"] = ["rider64"], ["Visual Studio"] = ["devenv"],
        ["SQL Server Management Studio 22"] = ["Ssms"], ["Microsoft Azure Storage Explorer"] = ["StorageExplorer"],
        ["Service Bus Explorer"] = ["ServiceBusExplorer"], ["PowerShell 7 (x64)"] = ["pwsh"], ["Bruno"] = ["Bruno"],
        ["WireGuard"] = ["wireguard"], ["Proton VPN"] = ["ProtonVPN.Client", "ProtonVPN.Launcher"], ["Bitwarden"] = ["Bitwarden"]
    };
    private readonly Lazy<string?> _expectedExecutablePath;

    public PinnedApp()
    {
        _expectedExecutablePath = new Lazy<string?>(() =>
        {
            var source = string.IsNullOrWhiteSpace(ExecutablePath)
                ? Shortcut is null ? null : ResolveShortcutTarget(Shortcut)
                : ExecutablePath;
            return ProcessIdentityReader.NormalizeExecutablePath(source);
        });
    }

    public required string Name { get; init; }
    public string? AppId { get; init; }
    public required string[] Patterns { get; init; }
    public string? Shortcut { get; init; }
    public string? ExecutablePath { get; init; }
    public required string[] ProcessNames { get; init; }
    public bool IsUserPin { get; init; }
    internal string? ExpectedExecutablePath => _expectedExecutablePath.Value;

    public static IReadOnlyList<PinnedApp> Load()
    {
        using var document = JsonDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "native-taskbar-pins.json")));
        var pinned = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Microsoft", "Internet Explorer", "Quick Launch", "User Pinned", "TaskBar");
        var state = DockPinStore.Load();
        var removed = state.Removed.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var builtIn = document.RootElement.GetProperty("pins").EnumerateArray().Select(item =>
        {
            var name = item.GetProperty("name").GetString()!;
            var patterns = item.GetProperty("taskbandPatterns").EnumerateArray().Select(p => p.GetString()!).ToArray();
            var shortcut = Directory.Exists(pinned) ? Directory.EnumerateFiles(pinned, "*.lnk").FirstOrDefault(path => patterns.Any(p => Path.GetFileName(path).Contains(Path.GetFileNameWithoutExtension(p), StringComparison.OrdinalIgnoreCase))) : null;
            return new PinnedApp
            {
                Name = name,
                AppId = item.TryGetProperty("appId", out var id) && id.ValueKind != JsonValueKind.Null ? id.GetString() : null,
                Patterns = patterns,
                Shortcut = shortcut,
                ProcessNames = Processes.GetValueOrDefault(name, [])
            };
        }).ToArray();
        var visibleBuiltIn = builtIn.Where(app => !removed.Contains(app.Name));
        var added = state.Added
            .Where(pin => !IsStaleSystemPin(pin) &&
                          !removed.Contains(pin.Name))
            .Select(pin => CreateUserPin(pin, builtIn))
            .Where(app => app is not null)
            .Select(app => app!);
        return visibleBuiltIn
            .Concat(added)
            .DistinctBy(app => app.Name, StringComparer.OrdinalIgnoreCase)
            .OrderBy(app =>
            {
                var idx = state.Order.FindIndex(n => n.Equals(app.Name, StringComparison.OrdinalIgnoreCase));
                return idx >= 0 ? idx : int.MaxValue;
            })
            .ToArray();
    }

    internal static bool IsStaleSystemPin(UserDockPin pin) =>
        string.Equals(pin.ProcessName, "TextInputHost", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(pin.ProcessName, "Windows365", StringComparison.OrdinalIgnoreCase) &&
        string.Equals(pin.Name, "Windows App", StringComparison.OrdinalIgnoreCase);

    internal static PinnedApp? CreateUserPin(UserDockPin pin, IReadOnlyList<PinnedApp> builtIn)
    {
        if (IsStaleSystemPin(pin)) return null;
        var appId = pin.AppId ?? ResolveLegacyPackageAppId(pin.ExecutablePath, builtIn);
        if (string.IsNullOrWhiteSpace(pin.ExecutablePath) && string.IsNullOrWhiteSpace(appId)) return null;
        if (string.IsNullOrWhiteSpace(pin.ProcessName)) return null;

        return new PinnedApp
        {
            Name = pin.Name,
            AppId = appId,
            Patterns = [],
            ExecutablePath = pin.ExecutablePath,
            ProcessNames = [pin.ProcessName],
            IsUserPin = true
        };
    }

    private static string? ResolveLegacyPackageAppId(string? executablePath, IReadOnlyList<PinnedApp> builtIn)
    {
        var family = PackageFamilyFromWindowsAppsPath(executablePath);
        if (family is null) return null;

        var matches = builtIn
            .Select(app => app.AppId)
            .Where(appId =>
            {
                if (string.IsNullOrWhiteSpace(appId)) return false;
                var separator = appId.IndexOf('!');
                return separator > 0 && appId[..separator].Equals(family, StringComparison.OrdinalIgnoreCase);
            })
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        return matches.Length == 1 ? matches[0] : null;
    }

    private static string? PackageFamilyFromWindowsAppsPath(string? executablePath)
    {
        if (string.IsNullOrWhiteSpace(executablePath)) return null;
        var normalized = executablePath.Replace('/', '\\');
        const string WindowsAppsMarker = "\\WindowsApps\\";
        var marker = normalized.LastIndexOf(WindowsAppsMarker, StringComparison.OrdinalIgnoreCase);
        if (marker < 0) return null;

        var packageStart = marker + WindowsAppsMarker.Length;
        var packageEnd = normalized.IndexOf('\\', packageStart);
        if (packageEnd < 0) return null;
        var packageDirectory = normalized[packageStart..packageEnd];
        var publisherSeparator = packageDirectory.LastIndexOf("__", StringComparison.Ordinal);
        if (publisherSeparator <= 0 || publisherSeparator + 2 >= packageDirectory.Length) return null;

        var packageDescriptor = packageDirectory[..publisherSeparator];
        var publisherId = packageDirectory[(publisherSeparator + 2)..];
        for (var separator = packageDescriptor.IndexOf('_'); separator >= 0;
             separator = packageDescriptor.IndexOf('_', separator + 1))
        {
            var versionStart = separator + 1;
            var versionEnd = packageDescriptor.IndexOf('_', versionStart);
            if (versionEnd <= versionStart || versionEnd == packageDescriptor.Length - 1) continue;
            var versionText = packageDescriptor[versionStart..versionEnd];
            if (!Version.TryParse(versionText, out _)) continue;

            var packageName = packageDescriptor[..separator];
            if (packageName.Length == 0) continue;
            return $"{packageName}_{publisherId}";
        }
        return null;
    }

    public bool IsRunning(IReadOnlySet<string> processes) => ProcessNames.Any(processes.Contains);

    internal bool HasSameIdentity(PinnedApp other) =>
        string.Equals(Name, other.Name, StringComparison.Ordinal) &&
        string.Equals(AppId, other.AppId, StringComparison.OrdinalIgnoreCase) &&
        string.Equals(Shortcut, other.Shortcut, StringComparison.OrdinalIgnoreCase) &&
        string.Equals(ExecutablePath, other.ExecutablePath, StringComparison.OrdinalIgnoreCase) &&
        IsUserPin == other.IsUserPin &&
        ProcessNames.SequenceEqual(other.ProcessNames, StringComparer.OrdinalIgnoreCase) &&
        Patterns.SequenceEqual(other.Patterns, StringComparer.OrdinalIgnoreCase);

    public bool IsRunning(IReadOnlyList<ProcessIdentity> processes) =>
        processes.Any(MatchesProcess);

    public bool MatchesProcess(string processName) => ProcessNames.Contains(processName, StringComparer.OrdinalIgnoreCase);

    internal bool MatchesProcess(string processName, string? executablePath)
        => MatchesProcess(processName, executablePath, appUserModelId: null);

    internal bool MatchesProcess(ProcessIdentity process) =>
        MatchesProcess(process.ProcessName, process.ExecutablePath, process.AppUserModelId);

    private bool MatchesProcess(string processName, string? executablePath, string? appUserModelId)
    {
        if (!MatchesProcess(processName)) return false;
        if (IsPackagedAppId && !string.IsNullOrWhiteSpace(appUserModelId))
        {
            return AppId!.Equals(appUserModelId, StringComparison.OrdinalIgnoreCase);
        }
        var expected = ExpectedExecutablePath;
        if (expected is null) return true;
        var candidate = ProcessIdentityReader.NormalizeExecutablePath(executablePath);
        return candidate is null ||
               expected.Equals(candidate, StringComparison.OrdinalIgnoreCase);
    }

    internal bool IsFileExplorer => Name.Equals("File Explorer", StringComparison.OrdinalIgnoreCase);
    private bool IsPackagedAppId => AppId?.Contains('!') == true;

    /// <summary>True for real folder windows only — not the shell desktop (Progman/WorkerW).</summary>
    internal static bool IsExplorerFolderClass(string className) =>
        className is "CabinetWClass" or "ExploreWClass";

    internal static bool IsExplorerFolderWindow(IntPtr window) =>
        window != IntPtr.Zero &&
        RunningAppSnapshot.IsTaskbarWindow(window) &&
        IsExplorerFolderClass(RunningAppSnapshot.WindowClass(window));

    /// <summary>Explicit Windows Explorer executable; never shell:AppsFolder AppId.</summary>
    internal static string FileExplorerExecutablePath =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");

    internal MacMakeover.Shell.AppWindowTarget ActivationTarget => new(Name, ProcessNames,
        IsFileExplorer ? FileExplorerExecutablePath : ExpectedExecutablePath,
        IsPackagedAppId ? AppId : null, IsFileExplorer);

    public async Task<MacMakeover.Shell.ActivationResult> ActivateOrLaunchAsync(CancellationToken cancellationToken = default)
    {
        // A first click can precede icon loading and shortcut resolution; keep that shell
        // metadata lookup off the input thread too.
        MacMakeover.Shell.AppWindowTarget target;
        try { target = await Task.Run(() => ActivationTarget, cancellationToken); }
        catch (OperationCanceledException) { return new(MacMakeover.Shell.ActivationOutcome.Cancelled, IntPtr.Zero, 0); }
        return await MacMakeover.Shell.AppWindowActivation.ActivateAsync(target, () =>
        {
            var startInfo = CreateLaunchStartInfo();
            return startInfo is not null && TryStart(startInfo);
        }, cancellationToken);
    }

    /// <summary>
    /// Launch target without starting a process. File Explorer always resolves to
    /// %WINDIR%\explorer.exe so a blank TaskBar .lnk / AppId path cannot no-op the click.
    /// </summary>
    internal ProcessStartInfo? CreateLaunchStartInfo()
    {
        if (IsFileExplorer)
        {
            return new ProcessStartInfo(FileExplorerExecutablePath) { UseShellExecute = true };
        }

        var target = IsPackagedAppId
            ? $"shell:AppsFolder\\{AppId}"
            : ExecutablePath ?? Shortcut ?? (AppId is null ? null : $"shell:AppsFolder\\{AppId}");
        if (target is null) return null;
        return new ProcessStartInfo(target) { UseShellExecute = true };
    }

    private static bool TryStart(ProcessStartInfo startInfo)
    {
        try
        {
            using var process = Process.Start(startInfo);
            // ShellExecute may accept a launch by handing off to an existing process.
            return true;
        }
        catch (System.ComponentModel.Win32Exception exception)
        {
            System.Diagnostics.Debug.WriteLine("Could not launch Dock target: " + exception.Message);
        }
        catch (FileNotFoundException exception)
        {
            System.Diagnostics.Debug.WriteLine("Could not launch Dock target: " + exception.Message);
        }
        catch (ArgumentException exception)
        {
            System.Diagnostics.Debug.WriteLine("Could not launch Dock target: " + exception.Message);
        }
        catch (InvalidOperationException exception)
        {
            System.Diagnostics.Debug.WriteLine("Could not launch Dock target: " + exception.Message);
        }
        return false;
    }

    /// <summary>
    /// Restore + verify foreground ownership using the same activation path as ordinary clicks.
    /// </summary>
    internal static Task<MacMakeover.Shell.ActivationResult> ActivateWindowsAsync(IEnumerable<IntPtr> windows,
        string name, CancellationToken cancellationToken = default) =>
        MacMakeover.Shell.AppWindowActivation.ActivateWindowsAsync(windows, name, cancellationToken);

    public bool Close()
    {
        var succeeded = false;
        foreach (var window in ClosableWindows())
        {
            try
            {
                if (!NativeMethods.IsWindow(window)) continue;
                succeeded |= NativeMethods.PostMessage(window, NativeMethods.WmClose, IntPtr.Zero, IntPtr.Zero);
            }
            catch (InvalidOperationException) { }
        }
        return succeeded;
    }

    public bool HasClosableWindows() => ClosableWindows().Length > 0;

    /// <summary>
    /// Current-session taskbar windows for this pin. File Explorer is restricted to
    /// CabinetWClass/ExploreWClass so the shell desktop is never treated as a folder window.
    /// </summary>
    internal IntPtr[] ClosableWindows()
    {
        return OpenWindowDescriptors().Select(window => window.Handle).ToArray();
    }

    internal IReadOnlyList<MacMakeover.Shell.AppWindow> OpenWindowDescriptors() =>
        MacMakeover.Shell.AppWindowActivation.FindWindows(ActivationTarget);

    public Image? LoadIcon(int size)
    {
        var overridePath = Path.Combine(AppContext.BaseDirectory, "Assets", "Dock", $"{Name}.png");
        if (File.Exists(overridePath))
        {
            try
            {
                using var overrideImage = Image.FromFile(overridePath);
                var normalized = DockIconNormalizer.Normalize(overrideImage, size);
                if (normalized is not null) return normalized;
            }
            catch (ArgumentException) { }
        }
        if (IsFileExplorer)
        {
            return LoadFileIcon(FileExplorerExecutablePath, size);
        }
        if (AppId is not null)
        {
            var packaged = LoadShellItemIcon($"shell:AppsFolder\\{AppId}", size);
            if (packaged is not null) return packaged;
        }
        var source = ExpectedExecutablePath;
        source ??= Shortcut;
        source ??= AppId is null ? null : $"shell:AppsFolder\\{AppId}";
        if (source is null) return null;
        return LoadShellItemIcon(source, size) ?? LoadFileIcon(source, size);
    }

    internal static Image? LoadFileIcon(string source, int size)
    {
        var result = NativeMethods.SHGetFileInfo(source, 0, out var info, (uint)System.Runtime.InteropServices.Marshal.SizeOf<NativeMethods.ShFileInfo>(), NativeMethods.ShgfiIcon | NativeMethods.ShgfiLargeIcon);
        if (result == IntPtr.Zero || info.Icon == IntPtr.Zero) return null;
        return DockIconHandle.Copy(info.Icon, size, ownsHandle: true);
    }

    private static string? ResolveShortcutTarget(string path)
    {
        object? shell = null; object? shortcut = null;
        try
        {
            var type = Type.GetTypeFromProgID("WScript.Shell");
            if (type is null) return null;
            shell = Activator.CreateInstance(type);
            shortcut = type.InvokeMember("CreateShortcut", System.Reflection.BindingFlags.InvokeMethod, null, shell, [path]);
            var target = shortcut?.GetType().InvokeMember("TargetPath", System.Reflection.BindingFlags.GetProperty, null, shortcut, null) as string;
            return string.IsNullOrWhiteSpace(target) ? null : Environment.ExpandEnvironmentVariables(target);
        }
        catch { return null; }
        finally
        {
            if (shortcut is not null && Marshal.IsComObject(shortcut)) Marshal.FinalReleaseComObject(shortcut);
            if (shell is not null && Marshal.IsComObject(shell)) Marshal.FinalReleaseComObject(shell);
        }
    }

    private static Image? LoadShellItemIcon(string path, int size)
    {
        NativeMethods.IShellItemImageFactory? factory = null;
        try
        {
            var id = typeof(NativeMethods.IShellItemImageFactory).GUID;
            NativeMethods.SHCreateItemFromParsingName(path, IntPtr.Zero, ref id, out factory);
            if (factory.GetImage(new Size(size, size), NativeMethods.ShellImageFlags.IconOnly | NativeMethods.ShellImageFlags.BiggerSizeOk, out var bitmap) != 0 || bitmap == IntPtr.Zero) return null;
            try { return CopyShellBitmap(bitmap, size); }
            finally { NativeMethods.DeleteObject(bitmap); }
        }
        catch { return null; }
        finally { if (factory is not null && Marshal.IsComObject(factory)) Marshal.FinalReleaseComObject(factory); }
    }

    private static Image? CopyShellBitmap(IntPtr handle, int size)
    {
        if (NativeMethods.GetObject(handle, Marshal.SizeOf<NativeMethods.BitmapObject>(), out var source) == 0 ||
            source.Width <= 0 || source.Height == 0)
        {
            return null;
        }

        var width = source.Width;
        var height = Math.Abs(source.Height);
        using var preserved = new Bitmap(width, height, PixelFormat.Format32bppPArgb);
        var pixels = preserved.LockBits(
            new Rectangle(0, 0, width, height),
            ImageLockMode.WriteOnly,
            PixelFormat.Format32bppPArgb);
        var deviceContext = NativeMethods.GetDC(IntPtr.Zero);
        try
        {
            var info = new NativeMethods.BitmapInfo
            {
                Header = new NativeMethods.BitmapInfoHeader
                {
                    Size = (uint)Marshal.SizeOf<NativeMethods.BitmapInfoHeader>(),
                    Width = width,
                    Height = -height,
                    Planes = 1,
                    BitCount = 32,
                    Compression = 0,
                    SizeImage = (uint)(Math.Abs(pixels.Stride) * height)
                }
            };
            if (deviceContext == IntPtr.Zero ||
                NativeMethods.GetDIBits(deviceContext, handle, 0, (uint)height, pixels.Scan0, ref info, 0) == 0)
            {
                return null;
            }
        }
        finally
        {
            if (deviceContext != IntPtr.Zero) NativeMethods.ReleaseDC(IntPtr.Zero, deviceContext);
            preserved.UnlockBits(pixels);
        }

        var result = new Bitmap(size, size, PixelFormat.Format32bppPArgb);
        using var graphics = Graphics.FromImage(result);
        graphics.CompositingMode = CompositingMode.SourceCopy;
        graphics.CompositingQuality = CompositingQuality.HighQuality;
        graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
        graphics.PixelOffsetMode = PixelOffsetMode.HighQuality;
        graphics.DrawImage(preserved, new Rectangle(0, 0, size, size));
        return result;
    }
}
