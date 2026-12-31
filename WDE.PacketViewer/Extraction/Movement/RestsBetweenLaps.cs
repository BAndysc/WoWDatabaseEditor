using System;
using System.Collections.Generic;
using System.Linq;
using WDE.PacketViewer.Extraction.Verification;
using WDE.PacketViewer.Mcp.SniffEvents;

namespace WDE.PacketViewer.Extraction.Movement;

/// <summary>Creatures of an entry which go around and sit down again, e.g. birds which circle and land.</summary>
/// <param name="Creatures">so many of them did it</param>
/// <param name="SatFor">in milliseconds, of the ones which were seen from the beginning to the end. null = there is none</param>
/// <param name="Packets">in which they sat down or got up</param>
public readonly record struct RestBetweenLaps(int Creatures, TimeRange? SatFor, IReadOnlyList<int> Packets)
{
    public string Describe() => $"No path is written: it does not go around for ever. {Creatures.Creatures()} of the entry {(Creatures == 1 ? "sits" : "sit")} down between the laps" +
        $"{(SatFor is { } time ? $" for {time}" : "")} and {(Creatures == 1 ? "gets" : "get")} up again (packets {Packets.First(ShownItems.InNote, p => $"{p}", ", ")}). A closed path never ends: " +
        "a script of the entry has to do the whole round, with its way to the place and the rest there";
}

/// <summary>Tells which creatures rest between the laps of their closed path.</summary>
internal sealed class RestsBetweenLaps(IReadOnlyList<SniffEventCollector> sniffs, IEnumerable<SniffedObject> creatures)
{
    /// <summary>One could have been disturbed.</summary>
    private const int LeastCreatures = 2;

    private readonly ILookup<uint, SniffedObject> creatures = creatures.ToLookup(c => c.Entry);
    private readonly Dictionary<uint, RestBetweenLaps?> known = [];

    /// <returns>null = nobody saw them rest</returns>
    public RestBetweenLaps? Of(uint entry)
    {
        if (!known.TryGetValue(entry, out var rest))
            known[entry] = rest = Find(entry);
        return rest;
    }

    private RestBetweenLaps? Find(uint entry)
    {
        var count = 0;
        var times = new List<int>();
        var packets = new List<int>();
        // (others of the entry can sit in their nests all the time, and get up when somebody attacks them)
        foreach (var creature in creatures[entry].Where(c => c.Tracks.Exists(t => t.IsCyclic)))
        {
            var before = packets.Count;
            foreach (var sighting in creature.Sightings)
                Read(sniffs[sighting.Sniff].EventsByGuid[sighting.Info.Guid], times, packets);
            if (packets.Count > before)
                ++count;
        }
        return count < LeastCreatures ? null : new RestBetweenLaps(count, times.Count > 0 ? new TimeRange(times.Min(), times.Max()) : null, packets);
    }

    private static void Read(IEnumerable<SniffEvent> events, List<int> times, List<int> packets)
    {
        long? satDownAt = null;
        foreach (var e in events)
            switch (e.Type)
            {
                case SniffEventType.StandState when e.InCombat != true:
                    packets.Add(e.Packet);
                    if (e.Id == 0 && satDownAt is { } since)
                        times.Add((int)(e.TimeMs - since));
                    satDownAt = e.Id == 0 ? null : e.TimeMs;
                    break;
                // (nobody knows what it did in between)
                case SniffEventType.OutOfRange or SniffEventType.CombatEnter or SniffEventType.Death or SniffEventType.Despawn:
                    satDownAt = null;
                    break;
            }
    }
}
