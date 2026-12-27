using System.Collections.Generic;
using System.Linq;

namespace WDE.PacketViewer.Extraction.Phases;

/// <summary>Finds the phase of the objects: they appear or disappear right after the player got or lost it.</summary>
public sealed class ObjectPhaseTracker<TKey> where TKey : notnull
{
    /// <summary>The objects of a phase are sent right after the phases of the player.</summary>
    private const long SameMomentMs = 1000;
    /// <summary>An object which stays longer than this after a phase ended is not of this phase.</summary>
    private const long StaysMs = 3000;

    private sealed class Item
    {
        public List<uint>? Candidates;
        public long AppearedAt;
    }

    private readonly Dictionary<TKey, Item> items = new();
    private readonly Dictionary<uint, long> removedAt = new();
    private List<uint>? added, removed;
    private long shiftAt = long.MinValue / 2;

    public void PhasesChanged(long time, List<uint>? added, List<uint>? removed)
    {
        shiftAt = time;
        this.added = added;
        this.removed = removed;
        foreach (var phase in removed ?? new List<uint>())
            removedAt[phase] = time;
    }

    public void Appeared(TKey key, long time)
    {
        if (!items.TryGetValue(key, out var item))
            item = items[key] = new Item();
        item.AppearedAt = time;
        if (time - shiftAt <= SameMomentMs && added != null)
            Narrow(item, added);
    }

    public void Left(TKey key, long time)
    {
        if (!items.TryGetValue(key, out var item))
            return;
        item.Candidates?.RemoveAll(phase => removedAt.TryGetValue(phase, out var at) && at > item.AppearedAt && time - at > StaysMs);
        if (time - shiftAt <= SameMomentMs && removed != null)
            Narrow(item, removed);
    }

    /// <summary>The phases it can be in, null = nothing tells that it is phased.</summary>
    public List<uint>? PhasesOf(TKey key) => items.TryGetValue(key, out var item) && item.Candidates is { Count: > 0 } phases ? phases : null;

    private static void Narrow(Item item, List<uint> phases)
    {
        if (item.Candidates is not { Count: > 0 } known)
        {
            item.Candidates = phases.ToList();
            return;
        }
        // no common one: it came into sight by chance at that moment, the older finding stays
        var common = known.Intersect(phases).ToList();
        if (common.Count > 0)
            item.Candidates = common;
    }
}
