using System.Collections.Generic;
using System.Linq;
using WDE.PacketViewer.Mcp.SniffEvents;

namespace WDE.PacketViewer.Extraction;

/// <summary>Creatures which stood, but were seen so shortly that they can have been at a stop between two moves.</summary>
/// <param name="sniffs">the sightings are of these</param>
/// <param name="creatures">all seen ones</param>
internal sealed class ShortStops(IReadOnlyList<SniffEventCollector> sniffs, IReadOnlyList<SniffedObject> creatures)
{
    /// <summary>Who wanders moves again sooner.</summary>
    private const int LongestStopSeconds = 20;
    /// <summary>One or two can be special.</summary>
    private const int MinOthers = 3;

    private readonly ILookup<(uint Entry, int Map), SniffedObject> ofEntry = creatures.ToLookup(c => (c.Entry, c.Map));

    /// <returns>for how many seconds it was seen, null = long enough to know that it stands there, or nothing tells that it could walk</returns>
    public long? Find(SeenPlace place)
    {
        // (ready to fight, or at work: one which wanders does not stand like that)
        if (place.Units.Exists(u => u.Moves > 0 || u.First.State?.Emotes.Usual > 0))
            return null;
        var others = ofEntry[(place.Units[0].Entry, place.Units[0].Map)].Where(c => !place.Units.Contains(c)).ToList();
        if (others.Count < MinOthers || others.Count(c => c.Moves > 0) * 2 <= others.Count)
            return null;
        var seconds = place.Units.SelectMany(u => u.Sightings.Select(s => MsInSight(sniffs[s.Sniff], u.GuidString))).Sum() / Amounts.MsPerSecond;
        return seconds < LongestStopSeconds ? seconds : null;
    }

    /// <summary>At most: it can have been away in between.</summary>
    private static long MsInSight(SniffEventCollector sniff, string guid)
    {
        if (sniff.EventsByGuid[guid].ToList() is not [var first, ..] events)
            return 0;
        var until = events[^1].Type is SniffEventType.OutOfRange or SniffEventType.Despawn ? events[^1].TimeMs : sniff.Events[^1].TimeMs;
        return until - first.TimeMs;
    }
}
