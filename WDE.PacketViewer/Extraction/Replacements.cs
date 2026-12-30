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

    private sealed class Seen
    {
        public readonly Queue<Gone> Gone = new();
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
                ofEntry.Gone.Clear();
            var places = new Dictionary<string, ScenePosition?>();
            foreach (var e in events)
                if (e is { Guid: { } guid, Entry: { } entry, Type: SniffEventType.Spawn or SniffEventType.InRange or SniffEventType.Despawn })
                    Add(e, guid, new Key(entry, e.IsOfCreature), places, seen);
        }
        foreach (var (entry, all) in seen)
            if (all.Pauses.Count >= Fewest && Amounts.IsAtLeast(all.Pauses.Count, all.Spawned, Mostly))
                found[entry] = new Replacement(all.Pauses.Count, all.Spawned, CombatTimes.Median(all.Pauses));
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
            ofEntry.Gone.Enqueue(new Gone(e.TimeMs, places.GetValueOrDefault(guid)));
            return;
        }
        ofEntry.Spawned++;
        while (ofEntry.Gone.TryPeek(out var old) && e.TimeMs - old.TimeMs > AtOnceMs)
            ofEntry.Gone.Dequeue();
        // (each one is replaced once. In the same moment a phase changes)
        if (ofEntry.Gone.TryPeek(out var gone) && gone.TimeMs < e.TimeMs && gone.At is { } from && places[guid] is { } to && from.DistanceTo(to) > OtherPlaceYards)
        {
            ofEntry.Gone.Dequeue();
            ofEntry.Pauses.Add((int)(e.TimeMs - gone.TimeMs));
        }
    }
}
