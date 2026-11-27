using System.Diagnostics;
using System.Reflection;

namespace MacMakeover.Dock;

internal static class DockResponsivenessTests
{
    internal static int Run()
    {
        try
        {
            if (!ArtworkDoesNotBlockInput()) return 1;
            if (!ArtworkOwnershipSurvivesDisposal()) return 2;
            if (!RefreshPreservesGesture()) return 3;
            if (!BackgroundCacheTracksResizeAndDispose()) return 5;
            return 0;
        }
        catch (Exception exception) { Console.Error.WriteLine(exception); return 4; }
    }

    private static bool ArtworkDoesNotBlockInput()
    {
        using var blocked = new ManualResetEventSlim();
        using var entered = new CountdownEvent(2);
        using var loader = new DockIconLoader(queueLimit: 2);
        var calls = 0;
        var wrongApartment = 0;
        Image? Load()
        {
            if (Thread.CurrentThread.GetApartmentState() != ApartmentState.STA) Interlocked.Increment(ref wrongApartment);
            Interlocked.Increment(ref calls);
            entered.Signal();
            blocked.Wait(TimeSpan.FromSeconds(5));
            return new Bitmap(2, 2);
        }
        var deliveries = 0;
        void Done(Image? image) { image?.Dispose(); Interlocked.Increment(ref deliveries); }
        using var a = loader.Request("a", Load, Done);
        using var b = loader.Request("b", Load, Done);
        try
        {
            if (!entered.Wait(2000)) return false;
            using var same = loader.Request("a", () => throw new Exception("Duplicate extraction"), Done);
            using var c = loader.Request("c", () => new Bitmap(2, 2), Done);
            using var d = loader.Request("d", () => new Bitmap(2, 2), Done);
            if (loader.Request("overflow", () => new Bitmap(2, 2), Done) is not null) return false;
            // A real WinForms timer must keep dispatching while both shell workers are blocked.
            var ticks = 0;
            using var timer = new System.Windows.Forms.Timer { Interval = 15 };
            timer.Tick += (_, _) => ticks++;
            timer.Start();
            if (!Wait(() => ticks >= 5, 1000) || calls != 2 || wrongApartment != 0) return false;
            blocked.Set();
            if (!Wait(() => Volatile.Read(ref deliveries) == 5, 3000)) return false;
            using var cached = loader.Request("a", () => throw new Exception("Cache miss"), Done);
            return Wait(() => Volatile.Read(ref deliveries) == 6, 1000) && calls == 2;
        }
        finally { blocked.Set(); }
    }

    private static bool ArtworkOwnershipSurvivesDisposal()
    {
        using var blocked = new ManualResetEventSlim();
        using var entered = new ManualResetEventSlim();
        using var finished = new ManualResetEventSlim();
        using var loader = new DockIconLoader(load: _ =>
        {
            entered.Set();
            blocked.Wait(TimeSpan.FromSeconds(5));
            finished.Set();
            return new Bitmap(2, 2);
        });
        using var owner = new Control();
        _ = owner.Handle;
        var item = new DockItem(Pin("late"), 28);
        item.RequestArtwork(owner, loader);
        try
        {
            if (!entered.Wait(2000)) return false;
            item.Dispose();
            owner.Dispose();
            blocked.Set();
            if (!finished.Wait(2000)) return false;
            Application.DoEvents();
            // A replacement uses a detached cached image; a disposed old owner cannot consume it.
            using var nextOwner = new Control();
            _ = nextOwner.Handle;
            using var replacement = new DockItem(Pin("late"), 28);
            replacement.RequestArtwork(nextOwner, loader);
            return Wait(() => Field<Image?>(replacement, "_icon") is not null, 2000);
        }
        finally { item.Dispose(); blocked.Set(); }
    }

    private static bool RefreshPreservesGesture()
    {
        using var form = new DockForm(Screen.PrimaryScreen!, [Pin("pinned")], true, false);
        var pointer = Field<DockPointerState>(form, "_pointer");
        var items = Field<List<DockItem>>(form, "_items");
        var added = new RunningAppSnapshot("other", "other", "qa-other", null, []);
        // Exercise the actual refresh method without capturing the user's mouse or opening an app.
        pointer.Press(0, MouseButtons.Left, true, Point.Empty, new Size(4, 4));
        Apply(form, [added]);
        if (!pointer.HasPress || items.Count != 1) return false;
        Apply(form, []); // latest snapshot wins while held
        if (pointer.Complete(0, MouseButtons.Left).ActivateIndex != 0) return false;
        Invoke(form, "ApplyDeferredState");
        if (items.Count != 1) return false;

        pointer.Press(0, MouseButtons.Left, true, Point.Empty, new Size(4, 4));
        Apply(form, [added]);
        pointer.Track(new Point(20, 0));
        if (!pointer.Complete(0, MouseButtons.Left).WasDragging) return false;
        Invoke(form, "ApplyDeferredState");
        if (items.Count != 2) return false;

        pointer.Press(1, MouseButtons.Left, false, Point.Empty, new Size(4, 4));
        Apply(form, []); // removing the actual pressed transient app must cancel
        if (pointer.HasPress || items.Count != 1) return false;

        pointer.Press(0, MouseButtons.Left, true, Point.Empty, new Size(4, 4));
        Apply(form, [added]);
        Invoke(form, "CancelPointerGesture", true, true); // capture loss
        if (pointer.HasPress || items.Count != 2) return false;
        pointer.Press(0, MouseButtons.Left, true, Point.Empty, new Size(4, 4));
        Apply(form, []);
        if (pointer.Complete(-1, MouseButtons.Left).ActivateIndex != -1) return false;
        Invoke(form, "ApplyDeferredState");
        return items.Count == 1;
    }

    private static bool BackgroundCacheTracksResizeAndDispose()
    {
        using var form = new DockForm(Screen.PrimaryScreen!, [Pin("pinned")], true, false);
        _ = form.Handle;
        Invoke(form, "PositionDock");
        using (var surface = new Bitmap(Math.Max(1, form.ClientSize.Width), Math.Max(1, form.ClientSize.Height)))
        using (var graphics = Graphics.FromImage(surface))
        {
            var args = new PaintEventArgs(graphics, new Rectangle(Point.Empty, surface.Size));
            Invoke(form, "RenderBackgroundForTest", args);
            Invoke(form, "RenderBackgroundForTest", args);
        }
        if (form.BackgroundRenderCount != 1) return false;

        form.Size = new Size(Math.Max(1, form.Size.Width - 20), Math.Max(1, form.Size.Height));
        using (var resized = new Bitmap(Math.Max(1, form.ClientSize.Width), Math.Max(1, form.ClientSize.Height)))
        using (var graphics = Graphics.FromImage(resized))
        {
            var args = new PaintEventArgs(graphics, new Rectangle(Point.Empty, resized.Size));
            Invoke(form, "RenderBackgroundForTest", args);
        }
        return form.BackgroundRenderCount == 2;
    }

    private static PinnedApp Pin(string name) => new() { Name = name, ProcessNames = ["qa-" + name], Patterns = [] };
    private static T Field<T>(object owner, string name) => (T)owner.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(owner)!;
    private static void Invoke(object owner, string name, params object[] args) =>
        owner.GetType().GetMethod(name, BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(owner, args);
    private static void Apply(DockForm form, IReadOnlyList<RunningAppSnapshot> apps) =>
        Invoke(form, "ApplyDockState", Array.Empty<ProcessIdentity>(), apps, 0, false);
    private static bool Wait(Func<bool> predicate, int milliseconds)
    {
        var timer = Stopwatch.StartNew();
        while (timer.ElapsedMilliseconds < milliseconds)
        {
            Application.DoEvents();
            if (predicate()) return true;
            Thread.Sleep(5);
        }
        return false;
    }
}
