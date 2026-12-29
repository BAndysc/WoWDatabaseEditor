using System;
using System.Collections.Generic;
using System.Linq;
using WDE.PacketViewer.Extraction.Drafts;
using WDE.PacketViewer.Mcp.SniffEvents;

namespace WDE.PacketViewer.Extraction.Extractors;

/// <summary>Talks which are parts of one long scene: the next speakers are summoned, and are silent for a while.</summary>
internal static class SceneChains
{
    /// <summary>So long after the last line of a scene the next one can still belong to it.</summary>
    private const int LongestPauseMs = 30000;

    /// <param name="plays">of the scene</param>
    /// <param name="all">the scenes of the sniffs</param>
    /// <returns>the scene which goes on with this one, null = there is none</returns>
    public static SeenScene? Before(IReadOnlyList<SeenScene> plays, IReadOnlyList<SeenScene> all)
    {
        var scene = plays[0];
        // (with another start it is a scene of its own)
        if (scene.Trigger is { Kind: not SceneTriggerKind.Spawn })
            return null;
        var begins = scene.Trigger?.TimeMs ?? scene.StartMs;
        var actors = scene.Actors.ToHashSet();
        return all.Where(before => before.Sniff == scene.Sniff && !plays.Contains(before) && before.StartMs < begins && begins - before.Lines[^1].TimeMs <= LongestPauseMs
                && before.Actors.Exists(actors.Contains))
            .MaxBy(before => before.StartMs);
    }

    /// <summary>So long after the start of a scene somebody can walk from it to the next one.</summary>
    private const int LongestWayMs = 180000;
    /// <summary>A shorter walk is only a step to the side, and no way to somebody.</summary>
    private const int ShortestWalkMs = 5000;
    /// <summary>Who comes speaks, or is spoken to, about when its walk ends.</summary>
    private const int ArrivalMs = 5000;

    /// <summary>One of its actors walked here from another scene and arrives when this one begins.</summary>
    /// <param name="Scene">where it comes from</param>
    /// <param name="Walk">to this scene</param>
    public readonly record struct Arrival(SeenScene Scene, SniffEvent Walk);

    /// <param name="plays">of the scene</param>
    /// <param name="all">the scenes of the sniffs</param>
    /// <param name="events">of the sniff of the first play</param>
    /// <returns>null = nobody came like that</returns>
    public static Arrival? ArrivalFrom(IReadOnlyList<SeenScene> plays, IReadOnlyList<SeenScene> all, IReadOnlyList<SniffEvent> events)
    {
        var scene = plays[0];
        // (a player can cross an area trigger on the way, but a quest or an option of a gossip is no chance)
        if (scene.Trigger is { Kind: not (SceneTriggerKind.Spawn or SceneTriggerKind.AreaTrigger) })
            return null;
        var actors = scene.Actors.ToHashSet();
        for (var i = events.FirstAt(scene.StartMs) - 1; i >= 0 && scene.StartMs - events[i].TimeMs <= LongestWayMs; --i)
        {
            if (events[i] is not { Type: SniffEventType.Move, Guid: { } walker, DurationMs: { } duration } walk || !actors.Remove(walker))
                continue;
            // (only its last walk counts)
            if (duration < ShortestWalkMs || Math.Abs(walk.TimeMs + duration - scene.StartMs) > ArrivalMs)
                continue;
            if (all.Where(before => before.Sniff == scene.Sniff && !plays.Contains(before) && before.StartMs < walk.TimeMs && walk.TimeMs - before.Lines[^1].TimeMs <= LongestPauseMs
                    && before.Actors.Contains(walker)).MaxBy(before => before.StartMs) is { } from)
                return new Arrival(from, walk);
        }
        return null;
    }
}
