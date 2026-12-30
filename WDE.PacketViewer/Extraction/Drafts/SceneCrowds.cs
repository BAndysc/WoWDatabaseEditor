using System;
using System.Collections.Generic;
using System.Linq;

namespace WDE.PacketViewer.Extraction.Drafts;

/// <summary>Actors of one entry which do the same at the same moments, e.g. the soldiers on a wagon who cheer together.</summary>
internal static class SceneCrowds
{
    /// <summary>What a creature does at a place of its own can't be done by all of them.</summary>
    private static bool IsForAll(SceneStep step) => step is { Position: null, Orientation: null, Route: null } or { Kind: SceneStepKind.Despawn };

    /// <param name="steps">of the scene</param>
    /// <param name="mainEntry">its creature with the number 1 starts the others</param>
    /// <returns>the entries whose actors need only one part, which all of them play</returns>
    public static HashSet<uint> Find(IReadOnlyList<SceneStep> steps, uint mainEntry)
    {
        var result = new HashSet<uint>();
        foreach (var ofEntry in steps.Where(s => s.Entry != mainEntry).GroupBy(s => s.Entry))
        {
            var actors = ofEntry.GroupBy(s => s.Number).Select(actor => actor.ToList()).ToList();
            if (actors.Count > 1 && actors.All(actor => actor.TrueForAll(IsForAll) && AreSame(actor, actors[0]))
                && !steps.Any(s => s.Kind == SceneStepKind.Summon && s.Id == ofEntry.Key && s.SummonedNumber != 0)) // (each is started when it is summoned)
                result.Add(ofEntry.Key);
        }
        return result;
    }

    private static bool AreSame(List<SceneStep> one, List<SceneStep> other)
    {
        if (one.Count != other.Count || one[0].AppearedAt != other[0].AppearedAt)
            return false;
        for (int i = 0; i < one.Count; ++i)
        {
            var (a, b) = (one[i], other[i]);
            if ((a.Kind, a.Id, a.Text, a.TargetEntry, a.TargetsPlayer, a.TargetsSelf) != (b.Kind, b.Id, b.Text, b.TargetEntry, b.TargetsPlayer, b.TargetsSelf) || a.Equipment != b.Equipment
                || Math.Abs(a.Time - b.Time) > SceneBuilder.SameMomentMs)
                return false;
        }
        return true;
    }
}
