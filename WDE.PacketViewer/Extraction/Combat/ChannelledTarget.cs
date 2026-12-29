using System.Collections.Generic;
using WDE.PacketViewer.Extraction.Verification;
using WDE.PacketViewer.Mcp.SniffEvents;

namespace WDE.PacketViewer.Extraction.Combat;

/// <summary>A creature channels on another one, though one of the same entry is closer: a script which takes the closest one takes the wrong one.</summary>
/// <param name="Unit">who channels</param>
/// <param name="Target">on whom</param>
/// <param name="Yards">how far away the target is</param>
/// <param name="ClosestYards">how far away the closest one of its entry is</param>
public readonly record struct FartherTarget(string Unit, string Target, float Yards, float ClosestYards);

/// <summary>Looks for the targets of channels which are not the closest ones. The places are those where the creatures were seen first, so whoever moved is left out.</summary>
internal sealed class ChannelledTargets(IReadOnlyDictionary<string, SniffObjectInfo> objects)
{
    /// <summary>Closer by less than this can be the same creature, spawned again.</summary>
    private const float MinDifference = 2;

    private Dictionary<uint, List<SniffObjectInfo>>? creatures;

    /// <returns>null = it is the closest one, or the places are not known</returns>
    public FartherTarget? Find(string unit, string target)
    {
        if (!objects.TryGetValue(unit, out var from) || !objects.TryGetValue(target, out var to) || from.Map != to.Map ||
            !StandsStill(from) || !StandsStill(to) || ScenePosition.Of(from.FirstPosition) is not { } place || ScenePosition.Of(to.FirstPosition) is not { } targetPlace)
            return null;
        var yards = place.DistanceTo(targetPlace);
        var closest = yards;
        foreach (var other in CreaturesOf(to.Entry))
            if (other != from && other.Map == from.Map && StandsStill(other) && ScenePosition.Of(other.FirstPosition) is { } at)
                closest = float.Min(closest, place.DistanceTo(at));
        return yards - closest >= MinDifference ? new FartherTarget(unit, target, yards, closest) : null;
    }

    /// <returns>how far away the target is, null = one of them moved, or nobody knows</returns>
    public float? YardsBetween(string unit, string target) =>
        objects.TryGetValue(unit, out var from) && objects.TryGetValue(target, out var to) && from.Map == to.Map && StandsStill(from) && StandsStill(to) &&
        ScenePosition.Of(from.FirstPosition) is { } place ? ScenePosition.Of(to.FirstPosition)?.DistanceTo(place) : null;

    private static bool StandsStill(SniffObjectInfo creature) => !creature.EventCounts.ContainsKey(SniffEventType.Move) && !creature.EventCounts.ContainsKey(SniffEventType.MoveRandom);

    private List<SniffObjectInfo> CreaturesOf(uint entry)
    {
        if (creatures == null)
        {
            creatures = [];
            foreach (var info in objects.Values)
                if (info is { IsCreature: true, IsPassenger: false })
                    (creatures.TryGetValue(info.Entry, out var known) ? known : creatures[info.Entry] = []).Add(info);
        }
        return creatures.GetValueOrDefault(entry) ?? [];
    }
}
