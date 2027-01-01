using System.Collections.Generic;
using System.Linq;
using WDE.PacketViewer.Extraction.Verification;
using WDE.PacketViewer.Mcp.SniffEvents;

namespace WDE.PacketViewer.Extraction.Combat;

/// <summary>The creatures which come into the world right after a line: it calls them.</summary>
/// <param name="Entry">of them</param>
/// <param name="Count">of those which come at once</param>
public readonly record struct CalledCreatures(uint Entry, int Count)
{
    private const int RightAfterMs = 1000;
    /// <summary>From the first place of the one who speaks: rooms of bosses are large.</summary>
    private const float NearYards = 80;
    /// <summary>A single one can respawn there by chance.</summary>
    private const int Several = 2;

    /// <returns>the most numerous ones, null = nobody comes</returns>
    public static CalledCreatures? After(SniffEvent line, IReadOnlyList<SniffEvent> events, IReadOnlyDictionary<string, SniffObjectInfo> objects)
    {
        if (ScenePosition.Of(objects.GetValueOrDefault(line.Guid!)?.FirstPosition) is not { } speaker)
            return null;
        var counts = new Dictionary<uint, (int Count, bool IsSummon)>();
        for (int i = events.FirstAt(line.TimeMs); i < events.Count && events[i].TimeMs <= line.TimeMs + RightAfterMs; ++i)
            if (events[i] is { Type: SniffEventType.Spawn, IsOfCreature: true, Guid: { } guid, Entry: { } entry } spawn && spawn.Packet > line.Packet && spawn.Map == line.Map &&
                objects.GetValueOrDefault(guid) is { SummonedByPlayer: false } info && ScenePosition.Of(spawn.Position ?? info.FirstPosition) is { } place && place.DistanceTo(speaker) <= NearYards)
            {
                var before = counts.GetValueOrDefault(entry);
                counts[entry] = (before.Count + 1, before.IsSummon || info.IsSummon);
            }
        var called = counts.Where(c => c.Value.IsSummon || c.Value.Count >= Several).ToList();
        if (called.Count == 0)
            return null;
        var most = called.MaxBy(c => c.Value.Count);
        return new CalledCreatures(most.Key, most.Value.Count);
    }
}
