using System.Collections.Generic;
using System.Linq;
using WDE.PacketViewer.Extraction.Drafts;
using WDE.PacketViewer.Extraction.Verification;
using WDE.PacketViewer.Mcp.SniffEvents;

namespace WDE.PacketViewer.Extraction;

/// <summary>Finds the entries of which a new one appears at another place as soon as one is gone: a pool chooses the places.</summary>
internal sealed class Replacements
{
    /// <summary>The pool answers in the next updates of the server.</summary>
    private const int AtOnceMs = 1000;
    /// <summary>Or it waits, always about the same time.</summary>
    private const int LongestWaitMs = 10000, WaitSpreadMs = 1000;
    /// <summary>In percent, of all which appeared: with more which are gone at that time, some fit by chance.</summary>
    private const int MostGone = 150;
    /// <summary>Closer it is the same place.</summary>
    private const float OtherPlaceYards = 5;
    /// <summary>Fewer can be chance.</summary>
    private const int Fewest = 3;
    /// <summary>In percent, of all which appeared.</summary>
    private const int Mostly = 50;

    /// <param name="Times">so often another one appeared at once</param>
    /// <param name="Spawned">so many appeared in all</param>
    /// <param name="AfterMs">the usual time</param>
    public readonly record struct Replacement(int Times, int Spawned, int AfterMs);

    private readonly record struct Gone(long TimeMs, ScenePosition? At);

    private readonly record struct Key(uint Entry, bool IsOfCreature);

    /// <param name="AfterMs">from the end of another one to the spawn</param>
    /// <param name="Spawn">the number of the spawn</param>
    private readonly record struct Wait(int AfterMs, int Spawn);

    private sealed class Seen
    {
        public readonly Queue<Gone> Gone = new();
        public readonly Queue<Gone> GoneBefore = new();
        public readonly List<Wait> Waits = [];
        public readonly List<int> Pauses = [];
        public int Spawned;
    }

    private readonly Dictionary<Key, Replacement> found = [];

    /// <param name="sniffs">the events of each, in the order of time</param>
    public Replacements(IEnumerable<IReadOnlyList<SniffEvent>> sniffs)
    {
        var seen = new Dictionary<Key, Seen>();
        foreach (var events in sniffs)
        {
            foreach (var ofEntry in seen.Values)
            {
                ofEntry.Gone.Clear();
                ofEntry.GoneBefore.Clear();
            }
            var places = new Dictionary<string, ScenePosition?>();
            foreach (var e in events)
                if (e is { Guid: { } guid, Entry: { } entry, Type: SniffEventType.Spawn or SniffEventType.InRange or SniffEventType.Despawn })
                    Add(e, guid, new Key(entry, e.IsOfCreature), places, seen);
        }
        foreach (var (entry, all) in seen)
            if (all.Pauses.Count >= Fewest && Amounts.IsAtLeast(all.Pauses.Count, all.Spawned, Mostly))
                found[entry] = new Replacement(all.Pauses.Count, all.Spawned, CombatTimes.Median(all.Pauses));
            else if (FindWait(all) is { } waits)
                found[entry] = waits;
    }

    /// <summary>The time after which most of them appear.</summary>
    private static Replacement? FindWait(Seen all)
    {
        if (all.Waits.Count < Fewest || Amounts.IsAtLeast(all.Waits.Count, all.Spawned, MostGone))
            return null;
        all.Waits.Sort((a, b) => a.AfterMs.CompareTo(b.AfterMs));
        var ofSpawn = new int[all.Spawned + 1];
        var (from, spawns, best, median) = (0, 0, 0, 0);
        for (int to = 0; to < all.Waits.Count; ++to)
        {
            if (ofSpawn[all.Waits[to].Spawn]++ == 0)
                spawns++;
            for (; all.Waits[to].AfterMs - all.Waits[from].AfterMs > WaitSpreadMs; ++from)
                if (--ofSpawn[all.Waits[from].Spawn] == 0)
                    spawns--;
            if (spawns > best)
                (best, median) = (spawns, all.Waits[(from + to) / 2].AfterMs);
        }
        return best >= Fewest && Amounts.IsAtLeast(best, all.Spawned, Mostly) ? new Replacement(best, all.Spawned, median) : null;
    }

    /// <returns>null = each place has its own</returns>
    public Replacement? Of(uint entry, bool isGameObject) => found.TryGetValue(new Key(entry, !isGameObject), out var replacement) ? replacement : null;

    private static void Add(SniffEvent e, string guid, Key key, Dictionary<string, ScenePosition?> places, Dictionary<Key, Seen> seen)
    {
        if (e.Type != SniffEventType.Despawn)
            places[guid] = ScenePosition.Of(e.Position);
        if (e.Type == SniffEventType.InRange)
            return;
        if (!seen.TryGetValue(key, out var ofEntry))
            ofEntry = seen[key] = new Seen();
        if (e.Type == SniffEventType.Despawn)
        {
            var end = new Gone(e.TimeMs, places.GetValueOrDefault(guid));
            ofEntry.Gone.Enqueue(end);
            ofEntry.GoneBefore.Enqueue(end);
            return;
        }
        ofEntry.Spawned++;
        while (ofEntry.GoneBefore.TryPeek(out var early) && e.TimeMs - early.TimeMs > LongestWaitMs)
            ofEntry.GoneBefore.Dequeue();
        foreach (var before in ofEntry.GoneBefore)
            if (IsElsewhere(before, e, places[guid]))
                ofEntry.Waits.Add(new Wait((int)(e.TimeMs - before.TimeMs), ofEntry.Spawned));
        while (ofEntry.Gone.TryPeek(out var old) && e.TimeMs - old.TimeMs > AtOnceMs)
            ofEntry.Gone.Dequeue();
        // (each one is replaced once. In the same moment a phase changes)
        if (ofEntry.Gone.TryPeek(out var gone) && IsElsewhere(gone, e, places[guid]))
        {
            ofEntry.Gone.Dequeue();
            ofEntry.Pauses.Add((int)(e.TimeMs - gone.TimeMs));
        }
    }

    private static bool IsElsewhere(Gone gone, SniffEvent spawn, ScenePosition? at) =>
        gone.TimeMs < spawn.TimeMs && gone.At is { } from && at is { } to && from.DistanceTo(to) > OtherPlaceYards;
}
