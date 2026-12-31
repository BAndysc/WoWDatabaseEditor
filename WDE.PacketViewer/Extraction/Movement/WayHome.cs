using System;
using System.Collections.Generic;
using System.Linq;
using WDE.PacketViewer.Mcp.SniffEvents;

namespace WDE.PacketViewer.Extraction.Movement;

/// <summary>A creature which saw an enemy, ran to it and gave up before the fight began goes back to its place: that is no path.</summary>
internal static class WayHome
{
    private const int LongestChaseMs = 60_000;
    private const float HomeYards = 2;

    /// <param name="sniffs">where it was seen</param>
    /// <param name="units">one spawn, in each of its lives</param>
    /// <param name="home">of the spawn</param>
    /// <returns>all its ways were such ones</returns>
    public static bool AreAll(IReadOnlyList<SniffEventCollector> sniffs, IReadOnlyList<SniffedObject> units, Vector3 home) =>
        units.Any(u => u.Tracks.Count > 0) && units.All(u => u.Tracks.TrueForAll(t => Vector3.Distance(t.Points[^1].Position, home) <= HomeYards && IsAfterReaction([.. sniffs[t.Sniff].EventsByGuid[u.GuidString]], t.FirstPacket)));

    /// <param name="events">of the creature, in the order of time</param>
    /// <param name="packet">where the way begins</param>
    internal static bool IsAfterReaction(IReadOnlyList<SniffEvent> events, int packet)
    {
        long? reaction = null;
        foreach (var e in events)
            if (e.Packet >= packet)
                return e.TimeMs - reaction <= LongestChaseMs;
            else if (e.Type == SniffEventType.AiReaction)
                reaction = e.TimeMs;
        return false;
    }
}
