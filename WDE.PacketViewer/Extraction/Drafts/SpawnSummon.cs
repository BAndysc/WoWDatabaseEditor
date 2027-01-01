using System;
using System.Collections.Generic;
using System.Linq;
using WDE.PacketViewer.Extraction.Movement;
using WDE.PacketViewer.Extraction.Verification;
using WDE.PacketViewer.Mcp.SniffEvents;

namespace WDE.PacketViewer.Extraction.Drafts;

/// <summary>A creature brings another one with a spell when it spawns, e.g. a prisoner the jailer whose death it waits for. Mostly that is over when the player comes, only the summoned one tells its spell.</summary>
/// <param name="Summoned">the entry of the one which comes</param>
/// <param name="Spell">which brings it</param>
/// <param name="Together">so many of them stood next to one of the others</param>
/// <param name="All">of the summoned ones</param>
public readonly record struct SpawnSummon(uint Summoned, uint Spell, int Together, int All)
{
    private const int LeastSeen = 3;
    /// <summary>In percent.</summary>
    private const int NearlyAll = 75;
    /// <summary>In yards.</summary>
    private const float NextToIt = 20;

    /// <param name="objects">of the sniff</param>
    /// <param name="summoner">the entry of who could do it</param>
    /// <param name="summoned">the entry of the ones which come</param>
    /// <returns>null = no spell brings them, or they come alone</returns>
    public static SpawnSummon? Find(IReadOnlyCollection<SniffObjectInfo> objects, uint summoner, uint summoned)
    {
        var seen = objects.Where(o => o.IsCreature && o.Entry == summoned && ScenePosition.Of(o.FirstPosition) != null).ToList();
        if (seen.Count < LeastSeen || seen.GroupBy(o => o.SummonedByPlayer ? null : o.CreatedBySpell).MaxBy(g => g.Count()) is not { Key: > 0 and var spell } bySpell || !Amounts.IsAtLeast(bySpell.Count(), seen.Count, NearlyAll))
            return null;
        List<ScenePosition> places = [.. objects.Where(o => o.IsCreature && o.Entry == summoner).Select(o => ScenePosition.Of(o.FirstPosition)).OfType<ScenePosition>()];
        var together = seen.Count(o => places.Exists(p => p.DistanceTo(ScenePosition.Of(o.FirstPosition)!.Value) <= NextToIt));
        return Amounts.IsAtLeast(together, seen.Count, NearlyAll) ? new SpawnSummon(summoned, spell, together, seen.Count) : null;
    }

    /// <summary>What it does at its spawn.</summary>
    /// <param name="entry">of the summoner</param>
    /// <param name="actor">its guid</param>
    public SceneStep StepOf(uint entry, string actor) => new() { Kind = SceneStepKind.Cast, Entry = entry, Actor = actor, Time = 0, Id = Spell, TargetsSelf = true };
}
