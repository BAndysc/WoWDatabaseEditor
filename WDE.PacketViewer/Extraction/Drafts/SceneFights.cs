using System;
using System.Collections.Generic;
using System.Linq;
using WDE.PacketViewer.Mcp.SniffEvents;

namespace WDE.PacketViewer.Extraction.Drafts;

/// <summary>The moves which a scene leaves out.</summary>
/// <param name="Entry">of the actor</param>
/// <param name="Count">of the moves</param>
/// <param name="FirstPacket">of the first one</param>
/// <param name="Why">for the reader of the draft</param>
public readonly record struct LeftOutMoves(uint Entry, int Count, int FirstPacket, string Why)
{
    /// <summary>Removes the steps and tells of which creatures they were.</summary>
    internal static List<LeftOutMoves> Remove(List<SceneStep> steps, Predicate<SceneStep> isLeftOut, string why)
    {
        var left = steps.Where(s => isLeftOut(s)).GroupBy(s => s.Entry).Select(g => new LeftOutMoves(g.Key, g.Count(), g.First().Packet, why)).ToList();
        steps.RemoveAll(isLeftOut);
        return left;
    }
}

/// <summary>What the actors of a scene do because they fight: the server moves them, and no script.</summary>
public static class SceneFights
{
    /// <summary>It goes to its enemy so long before the client is told that it fights.</summary>
    private const int OpeningMs = 500;

    private readonly record struct Fight(long FromMs, long ToMs);

    /// <param name="steps">of the scene, without the moves of fights afterwards</param>
    /// <param name="events">of the sniff</param>
    /// <param name="startMs">when the scene starts in the sniff</param>
    public static IReadOnlyList<LeftOutMoves> RemoveMoves(List<SceneStep> steps, IReadOnlyList<SniffEvent> events, long startMs)
    {
        var fights = new Dictionary<string, List<Fight>>();
        foreach (var actor in steps.Where(s => s is { Kind: SceneStepKind.Move, Actor: not null }).Select(s => s.Actor!).Distinct())
            fights[actor] = [];
        var since = new Dictionary<string, long>();
        foreach (var e in events)
            if (e.Guid == null || !fights.TryGetValue(e.Guid, out var ofActor))
                continue;
            else if (e.Type == SniffEventType.CombatEnter)
                since.TryAdd(e.Guid, e.TimeMs);
            else if (e.Type is SniffEventType.CombatExit or SniffEventType.Death or SniffEventType.Despawn or SniffEventType.OutOfRange && since.Remove(e.Guid, out var from))
                ofActor.Add(new Fight(from - OpeningMs, e.TimeMs));
        foreach (var (actor, from) in since)
            fights[actor].Add(new Fight(from - OpeningMs, long.MaxValue));

        bool IsInFight(SceneStep step) => step is { Kind: SceneStepKind.Move, Actor: { } actor } && step.Time + startMs is var at && fights[actor].Exists(f => at >= f.FromMs && at < f.ToMs);
        return LeftOutMoves.Remove(steps, IsInFight, "it goes to its enemy in a fight");
    }
}
