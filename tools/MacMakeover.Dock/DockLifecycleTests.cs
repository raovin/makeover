namespace MacMakeover.Dock;

/// <summary>Exercises ownership without showing windows or touching live pins.</summary>
internal static class DockLifecycleTests
{
    internal static int Run()
    {
        try
        {
            if (!TestPinReconciliation()) return 1;
            if (!TestFailedReplacement()) return 2;
            if (!TestMenuOwnerDisposal()) return 3;
            if (!TestTaskbarRestoreIdentity()) return 5;
            if (!TestAiPinsAndOrder()) return 6;
            if (!TestRunningAiVisibility()) return 7;
            if (!DockPinStore.CorruptionSafetySelfTest()) return 8;
            return 0;
        }
        catch (Exception exception)
        {
            Console.Error.WriteLine(exception);
            return 4;
        }
    }

    private static PinnedApp Pin(string name, string? executable = null) => new()
    {
        Name = name,
        Patterns = [],
        ProcessNames = [name],
        ExecutablePath = executable ?? Path.Combine(Path.GetTempPath(), name + ".exe"),
        IsUserPin = true
    };

    private static bool TestPinReconciliation()
    {
        using var aIcon = new Bitmap(2, 2);
        using var bIcon = new Bitmap(2, 2);
        using var cIcon = new Bitmap(2, 2);
        using var a = new DockItem(Pin("A"), aIcon);
        using var b = new DockItem(Pin("B"), bIcon);
        using var c = new DockItem(Pin("C"), cIcon);
        var loads = 0;
        var loadedIcons = new List<Bitmap>();
        DockItem Create(PinnedApp pin)
        {
            loads++;
            var icon = new Bitmap(2, 2);
            loadedIcons.Add(icon);
            return new DockItem(pin, icon);
        }

        try
        {
            var reordered = DockPinReconciler.Reconcile([a, b, c], [Pin("C"), Pin("A"), Pin("B")], Create);
            if (loads != 0 || !ReferenceEquals(reordered[0], c) ||
                !ReferenceEquals(reordered[1], a) || !ReferenceEquals(reordered[2], b) ||
                IsDisposed(aIcon) || IsDisposed(bIcon) || IsDisposed(cIcon)) return false;

            var removed = DockPinReconciler.Reconcile(reordered, [Pin("A"), Pin("B")], Create);
            if (loads != 0 || !IsDisposed(cIcon) || IsDisposed(aIcon) || IsDisposed(bIcon)) return false;

            var changedB = Pin("B", Path.Combine(Path.GetTempPath(), "replacement", "B.exe"));
            var changed = DockPinReconciler.Reconcile(removed, [Pin("A"), changedB, Pin("D")], Create);
            if (loads != 2 || !ReferenceEquals(changed[0], a) || ReferenceEquals(changed[1], b) ||
                !IsDisposed(bIcon) || IsDisposed(aIcon) || loadedIcons.Any(IsDisposed)) return false;

            var cleared = DockPinReconciler.Reconcile(changed, [], Create);
            return cleared.Count == 0 && loads == 2 && IsDisposed(aIcon) && loadedIcons.All(IsDisposed);
        }
        finally
        {
            foreach (var icon in loadedIcons) icon.Dispose();
        }
    }

    private static bool TestFailedReplacement()
    {
        using var oldIcon = new Bitmap(2, 2);
        using var newIcon = new Bitmap(2, 2);
        using var oldItem = new DockItem(Pin("A"), oldIcon);
        try
        {
            DockPinReconciler.Reconcile([oldItem], [Pin("B"), Pin("C")], pin =>
                pin.Name == "B" ? new DockItem(pin, newIcon) : throw new InvalidOperationException("Test failure"));
            return false;
        }
        catch (InvalidOperationException)
        {
            return !IsDisposed(oldIcon) && IsDisposed(newIcon);
        }
    }

    private static bool TestAiPinsAndOrder()
    {
        const string betaId = "openai.codexbeta_2p2nqsd0c76g0!app";
        var beta = new PinnedApp
        {
            Name = "ChatGPT (Beta)", AppId = betaId, Patterns = [], ProcessNames = ["ApplicationFrameHost"]
        };
        PinnedApp[] pins = [Pin("Explorer"), Pin("Grok Bot"), Pin("Cursor"), beta, Pin("Zed")];
        return DockAiApps.VisiblePins(pins, aiHidden: true).Select(pin => pin.Name)
                   .SequenceEqual(["Explorer", "Cursor", "Zed"]) &&
               DockAiApps.MergePinOrder(pins, ["Zed", "Explorer", "Cursor"])
                   .SequenceEqual(["Zed", "Grok Bot", "Explorer", "ChatGPT (Beta)", "Cursor"]) &&
               DockAiApps.MergePinOrder(pins, ["Zed"])
                   .SequenceEqual(["Zed", "Grok Bot", "Cursor", "ChatGPT (Beta)"]) &&
               DockAiApps.VisiblePins(pins, aiHidden: false).SequenceEqual(pins);
    }

    private static bool TestRunningAiVisibility()
    {
        RunningAppSnapshot[] apps =
        [
            new("claude", "Claude", "Claude", null, []),
            new("codex", "Codex", "ApplicationFrameHost", null, [], "OpenAI.Codex_2p2nqsd0c76g0!App"),
            new("grok", "Grok Bot", "Unknown", @"C:\Apps\Grok Bot.exe", []),
            new("gemini", "Gemini", "Gemini", null, []),
            new("antigravity", "Antigravity", "Unknown", null, [], "Google.Antigravity"),
            new("chrome", "ChatGPT", "chrome", null, []),
            new("cursor", "Cursor", "Cursor", null, []),
            new("zed", "Zed", "Zed", null, []),
            new("helper", "Claude Helper", "Claude Helper", null, [])
        ];
        return DockAiApps.VisibleRunningApps(apps, aiHidden: true).Select(app => app.Key)
                   .SequenceEqual(["chrome", "cursor", "zed", "helper"]) &&
               DockAiApps.VisibleRunningApps(apps, aiHidden: false).SequenceEqual(apps);
    }

    private static bool TestMenuOwnerDisposal()
    {
        using var owner = new Control();
        using var menu = new ContextMenuStrip();
        using var monitor = DockForm.DisposeAfterClose(owner, menu);
        // Creating a menu must not install a desktop hook before it is opened.
        if (monitor.IsActive || owner.IsHandleCreated) return false;
        owner.Dispose();
        if (!menu.IsDisposed || monitor.IsActive) return false;

        using var secondOwner = new Control();
        using var secondMenu = new ContextMenuStrip();
        using var secondMonitor = DockForm.DisposeAfterClose(secondOwner, secondMenu);
        secondMenu.Dispose();
        secondOwner.Dispose();
        return secondMenu.IsDisposed && !secondMonitor.IsActive;
    }

    private static bool IsDisposed(Image image)
    {
        try { _ = image.Width; return false; }
        catch (ArgumentException) { return true; }
    }

    private static bool TestTaskbarRestoreIdentity() =>
        NativeTaskbarIdentity.Matches("Shell_TrayWnd", "explorer", 2, 2) &&
        NativeTaskbarIdentity.Matches("Shell_SecondaryTrayWnd", "EXPLORER", 2, 2) &&
        !NativeTaskbarIdentity.Matches("Chrome_WidgetWin_1", "chrome", 2, 2) &&
        !NativeTaskbarIdentity.Matches("CabinetWClass", "explorer", 2, 2) &&
        !NativeTaskbarIdentity.Matches("Progman", "explorer", 2, 2) &&
        !NativeTaskbarIdentity.Matches("Shell_TrayWnd", "chrome", 2, 2) &&
        !NativeTaskbarIdentity.Matches("Shell_TrayWnd", "explorer", 1, 2) &&
        !NativeTaskbarIdentity.Matches(string.Empty, "explorer", 2, 2);
}
