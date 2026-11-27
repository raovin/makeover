using System.Diagnostics;

namespace MacMakeover.Dock;

/// <summary>Only disposable probe processes are terminated by these tests.</summary>
internal static class AppQuitTests
{
    internal static int Run()
    {
        try
        {
            if (!TestIdentity()) return 1;
            if (!TestQuitAfterClosingToTray()) return 2;
            return 0;
        }
        catch (Exception exception)
        {
            Console.Error.WriteLine(exception);
            return 3;
        }
    }

    private static bool TestIdentity()
    {
        var root = Path.Combine(Path.GetTempPath(), "VesperQuitIdentity");
        var selected = Path.Combine(root, "selected", "chrome.exe");
        var other = Path.Combine(root, "other", "chrome.exe");
        var target = new AppQuitTarget("Chrome", ["chrome"], selected);
        var package = new AppQuitTarget("Packaged app", ["app"], null, "Selected_package!App");
        return target.Matches(new ProcessIdentity("CHROME", selected.ToUpperInvariant())) &&
            !target.Matches(new ProcessIdentity("chrome", other)) &&
            !target.Matches(new ProcessIdentity("chrome", null)) &&
            !target.Matches(new ProcessIdentity("other", selected)) &&
            package.Matches(new ProcessIdentity("app", null, "Selected_package!App")) &&
            !package.Matches(new ProcessIdentity("app", null, "Other_package!App")) &&
            !package.Matches(new ProcessIdentity("app", null)) &&
            !(package with { ExecutablePath = selected }).Matches(
                new ProcessIdentity("app", selected, "Other_package!App")) &&
            !new AppQuitTarget("Unknown", ["app"], null).IsAllowed &&
            !new AppQuitTarget("File Explorer", ["explorer"], selected).IsAllowed &&
            !new AppQuitTarget("Hosted app", ["ApplicationFrameHost"], selected).IsAllowed &&
            !new AppQuitTarget("Dock", ["MacMakeover.Dock"], Environment.ProcessPath).IsAllowed;
    }

    private static bool TestQuitAfterClosingToTray()
    {
        var directory = Path.Combine(Path.GetTempPath(), "MacMakeover", "quit-tests", Guid.NewGuid().ToString("N"));
        var probes = new List<Process>();
        try
        {
            var selectedPath = CopyProbe(Path.Combine(directory, "selected"));
            var otherPath = CopyProbe(Path.Combine(directory, "other"));
            var helperPath = Path.Combine(Path.GetDirectoryName(selectedPath)!, "QuitHelper.exe");
            File.Copy(selectedPath, helperPath);
            File.Copy(selectedPath, Path.Combine(Path.GetDirectoryName(selectedPath)!, "MacMakeover.MenuHost.exe"));
            var readyPath = Path.Combine(directory, "helper.pid");

            var selected = StartProbe(selectedPath, "--quit-probe-window", readyPath);
            probes.Add(selected);
            if (!WaitUntil(() =>
                {
                    selected.Refresh();
                    return selected.MainWindowHandle != IntPtr.Zero && File.Exists(readyPath);
                })) throw new InvalidOperationException(selected.HasExited
                    ? $"Quit probe exited with {selected.ExitCode}: {selected.StandardError.ReadToEnd()}"
                    : $"Quit probe did not expose its window. Helper PID file exists: {File.Exists(readyPath)}.");
            var helperIds = File.ReadAllLines(readyPath).Select(int.Parse).ToArray();
            var helper = Process.GetProcessById(helperIds[0]);
            probes.Add(helper);
            var sharedHelper = Process.GetProcessById(helperIds[1]);
            probes.Add(sharedHelper);
            var sameApp = StartProbe(selectedPath, "--quit-probe-background");
            probes.Add(sameApp);
            var other = StartProbe(otherPath, "--quit-probe-background");
            probes.Add(other);

            var pin = new PinnedApp
            {
                Name = "Vesper Quit Probe",
                Patterns = [],
                ProcessNames = ["QuitProbe"],
                ExecutablePath = selectedPath,
                IsUserPin = true
            };
            using var item = new DockItem(pin, (Image?)null);
            var target = item.QuitTarget!;
            if (!AppQuitter.IsRunning(target)) return false;
            var confirmations = 0;
            using (var cancelMenu = DockForm.BuildContextMenu(item, _ => { confirmations++; return false; }))
            {
                var quit = cancelMenu.Items.OfType<ToolStripMenuItem>().SingleOrDefault(entry => entry.Text == "Quit application…");
                if (quit is null) return false;
                quit.PerformClick();
                if (confirmations != 1 || selected.HasExited || helper.HasExited || other.HasExited) return false;
            }

            var snapshot = new RunningAppSnapshot("quit-probe", pin.Name, "QuitProbe", selectedPath, [selected.MainWindowHandle]);
            using (var dynamicItem = new DockItem(snapshot, 28))
            using (var dynamicMenu = DockForm.BuildContextMenu(dynamicItem))
            {
                if (!dynamicMenu.Items.OfType<ToolStripMenuItem>().Any(entry => entry.Text == "Quit application…")) return false;
            }
            if (!item.Close() || !WaitUntil(() =>
                {
                    selected.Refresh();
                    return !selected.HasExited && selected.MainWindowHandle == IntPtr.Zero;
                })) return false;
            using (var backgroundMenu = DockForm.BuildContextMenu(item))
            {
                if (backgroundMenu.Items.OfType<ToolStripMenuItem>().Any(entry => entry.Text == "Close All Windows") ||
                    !backgroundMenu.Items.OfType<ToolStripMenuItem>().Any(entry => entry.Text == "Quit application…")) return false;
            }

            var result = AppQuitter.QuitAsync(target, name =>
            {
                confirmations++;
                return name == pin.Name;
            }).GetAwaiter().GetResult();
            if (result != AppQuitResult.Exited || confirmations != 2 ||
                !selected.WaitForExit(3000) || !helper.WaitForExit(3000) || !sameApp.WaitForExit(3000) ||
                other.HasExited || sharedHelper.HasExited ||
                AppQuitter.IsRunning(target)) return false;
            using var stoppedMenu = DockForm.BuildContextMenu(item);
            return !stoppedMenu.Items.OfType<ToolStripMenuItem>().Any(entry => entry.Text == "Quit application…");
        }
        finally
        {
            foreach (var process in probes)
            {
                try
                {
                    if (!process.HasExited) process.Kill(entireProcessTree: true);
                    process.WaitForExit(1000);
                }
                catch (InvalidOperationException) { }
                catch (System.ComponentModel.Win32Exception) { }
                finally { process.Dispose(); }
            }
            try { Directory.Delete(directory, recursive: true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    private static string CopyProbe(string directory)
    {
        Directory.CreateDirectory(directory);
        var executable = Path.Combine(directory, "QuitProbe.exe");
        File.Copy(Environment.ProcessPath!, executable);
        foreach (var name in new[] { "MacMakeover.Dock.dll", "MacMakeover.Dock.deps.json", "MacMakeover.Dock.runtimeconfig.json" })
        {
            File.Copy(Path.Combine(AppContext.BaseDirectory, name), Path.Combine(directory, name));
        }
        return executable;
    }

    private static Process StartProbe(string executable, params string[] arguments)
    {
        var start = new ProcessStartInfo(executable)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardError = true
        };
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
        return Process.Start(start) ?? throw new InvalidOperationException("Could not start Quit probe.");
    }

    private static bool WaitUntil(Func<bool> condition)
    {
        var timer = Stopwatch.StartNew();
        while (timer.ElapsedMilliseconds < 5000)
        {
            Application.DoEvents();
            if (condition()) return true;
            Thread.Sleep(20);
        }
        return condition();
    }

    internal static bool TryRunProbe(string[] args)
    {
        var previewIndex = Array.IndexOf(args, "--quit-menu-preview");
        if (previewIndex >= 0 && previewIndex + 1 < args.Length)
        {
            ShowMenuPreview(args[previewIndex + 1]);
            return true;
        }
        if (args.Contains("--quit-probe-background"))
        {
            Thread.Sleep(Timeout.Infinite);
            return true;
        }
        var index = Array.IndexOf(args, "--quit-probe-window");
        if (index < 0 || index + 1 >= args.Length) return false;
        ApplicationConfiguration.Initialize();
        using var helper = StartProbe(Path.Combine(AppContext.BaseDirectory, "QuitHelper.exe"), "--quit-probe-background");
        using var shared = StartProbe(Path.Combine(AppContext.BaseDirectory, "MacMakeover.MenuHost.exe"), "--quit-probe-background");
        File.WriteAllLines(args[index + 1], [helper.Id.ToString(), shared.Id.ToString()]);
        using var window = new Form
        {
            Text = "Vesper Quit Probe",
            StartPosition = FormStartPosition.Manual,
            Location = new Point(-30000, -30000),
            Size = new Size(320, 180)
        };
        window.FormClosing += (_, closing) =>
        {
            closing.Cancel = true;
            window.Hide();
        };
        Application.Run(window);
        return true;
    }

    private static void ShowMenuPreview(string name)
    {
        ApplicationConfiguration.Initialize();
        var pin = PinnedApp.Load().Single(app => app.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
        using var item = new DockItem(pin, 28);
        using var menu = DockForm.BuildContextMenu(item);
        using var window = new Form
        {
            Text = "Vesper Dock Menu Preview",
            StartPosition = FormStartPosition.CenterScreen,
            ClientSize = new Size(440, 180),
            BackColor = Color.FromArgb(30, 35, 46),
            ForeColor = Color.White,
            ContextMenuStrip = menu
        };
        window.Controls.Add(new Label
        {
            Text = $"{name}\nRight-click to open the Dock menu.",
            AutoSize = true,
            Location = new Point(28, 28),
            Font = SystemFonts.MessageBoxFont
        });
        Application.Run(window);
    }
}
