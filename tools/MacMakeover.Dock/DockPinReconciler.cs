namespace MacMakeover.Dock;

internal static class DockPinReconciler
{
    internal static IReadOnlyList<DockItem> Reconcile(
        IReadOnlyList<DockItem> previous,
        IReadOnlyList<PinnedApp> pins,
        Func<PinnedApp, DockItem> create)
    {
        var remaining = previous.ToDictionary(item => item.Name, StringComparer.OrdinalIgnoreCase);
        var result = new List<DockItem>(pins.Count);
        var created = new List<DockItem>();
        var retired = new List<DockItem>();
        try
        {
            foreach (var pin in pins)
            {
                if (remaining.Remove(pin.Name, out var existing))
                {
                    if (existing.PinnedDefinition!.HasSameIdentity(pin))
                    {
                        result.Add(existing);
                        continue;
                    }
                    retired.Add(existing);
                }

                var item = create(pin);
                created.Add(item);
                result.Add(item);
            }
        }
        catch
        {
            // Keep the old visible items usable if a replacement cannot be built.
            foreach (var item in created) item.Dispose();
            throw;
        }

        foreach (var item in retired) item.Dispose();
        foreach (var item in remaining.Values) item.Dispose();
        return result;
    }
}
