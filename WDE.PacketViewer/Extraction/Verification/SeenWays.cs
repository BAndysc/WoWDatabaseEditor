using System.Collections.Generic;
using System.Runtime.InteropServices;
using WDE.PacketViewer.Extraction.Drafts;
using WDE.QueryGenerators.Base;

namespace WDE.PacketViewer.Extraction.Verification;

/// <summary>How long the ways to the closest thing of an entry, or back to the own place, take only the sniff tells. One script asks for its ways in their order.</summary>
/// <param name="steps">of the sniff</param>
internal sealed class SeenWays(IReadOnlyList<SceneStep> steps)
{
    /// <summary>For a way which nobody saw.</summary>
    private const int LongestMs = 10000;
    /// <summary>In yards.</summary>
    private const float SamePlace = 2;

    private readonly Dictionary<(uint Entry, SpellTargetEntry? Goal), int> asked = new();

    /// <param name="entry">who goes</param>
    /// <param name="goal">null = to its own place</param>
    /// <param name="leaves">when</param>
    /// <param name="scene">is told when the time is only estimated</param>
    /// <returns>when it is there. (each time it goes there counts, the last one again and again)</returns>
    public TimeRange NextArrival(uint entry, SpellTargetEntry? goal, TimeRange leaves, ScriptedScene scene)
    {
        ref var number = ref CollectionsMarshal.GetValueRefOrAddDefault(asked, (entry, goal), out _);
        number++;
        SceneStep? way = null;
        var seen = 0;
        foreach (var step in steps)
        {
            if (step.Kind != SceneStepKind.Move || step.Entry != entry || !(goal == null ? step.ToHome : step.Goal?.Target == goal))
                continue;
            way = step;
            if (++seen == number)
                break;
        }
        return ArrivalOf(way, leaves, scene);
    }

    /// <summary>To a place, from one which is not known: the entry has several spawns.</summary>
    /// <param name="entry">who goes</param>
    /// <param name="goal">the place</param>
    /// <param name="leaves">when</param>
    /// <param name="scene">is told when the time is only estimated</param>
    public TimeRange ArrivalAt(uint entry, ScenePosition goal, TimeRange leaves, ScriptedScene scene)
    {
        SceneStep? way = null;
        foreach (var step in steps)
            if (step.Kind == SceneStepKind.Move && step.Entry == entry && ScenePosition.Of(step.Position) is { } place && place.DistanceTo(goal) <= SamePlace)
            {
                way = step;
                break;
            }
        return ArrivalOf(way, leaves, scene);
    }

    private static TimeRange ArrivalOf(SceneStep? way, TimeRange leaves, ScriptedScene scene)
    {
        if (way != null)
            return leaves.Later(way.MovesMs);
        var arrival = leaves.Later(new TimeRange(0, LongestMs));
        scene.Travels.Add(new EstimatedTravel(arrival, LongestMs));
        return arrival;
    }
}
