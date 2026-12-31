using System;
using System.Collections.Generic;
using System.Linq;
using WDE.PacketViewer.Extraction.Extractors;
using WDE.PacketViewer.Extraction.Movement;
using WDE.PacketViewer.Extraction.Verification;
using WDE.PacketViewer.Mcp.SniffEvents;

namespace WDE.PacketViewer.Extraction.Drafts;

/// <summary>Nothing starts the steps, and they come again and again: the creatures do that all day, and a scene would copy some minutes of it.</summary>
public static class SceneRoutine
{
    private const int EnoughSteps = 10;
    /// <summary>The same step comes at least that many times.</summary>
    private const int OftenEnough = 3;
    /// <summary>In percent of all steps.</summary>
    private const int NearlyAll = 75;
    /// <summary>Places closer to each other are the same.</summary>
    private const float SamePlaceYards = 2;

    /// <param name="steps">of the scene, when nothing is known to start it</param>
    /// <returns>null = it looks like a scene</returns>
    public static string? Find(IReadOnlyList<SceneStep> steps)
    {
        var repeated = steps.Where(s => steps.Count(IsSameAs(s)) >= OftenEnough).ToList();
        // (what comes after the last one, e.g. a fight, ends the routine)
        if (steps.Count < EnoughSteps || !Amounts.IsAtLeast(repeated.Count, steps.Count, NearlyAll) || steps.Except(repeated).Any(s => s.Kind == SceneStepKind.Talk && s.Time < repeated[^1].Time))
            return null;
        List<string> kinds = [];
        if (repeated.Exists(s => s.Kind == SceneStepKind.Move))
            kinds.Add($"a path (kind '{PatrolExtractor.KindName}')");
        if (repeated.Exists(s => s.Kind != SceneStepKind.Move))
            kinds.Add($"timers (kind '{AmbientExtractor.KindName}')");
        return DraftQuestion.Of($"is this a scene at all? Nothing starts it, and {repeated.Count} of the {steps.Count} steps come {OftenEnough} times or more: rather the creatures do this all the time. " +
                                $"Then don't apply the draft, which copies {steps[^1].Time.Seconds()} of it, and take {string.Join(" and ", kinds)} from sniff_extract_candidates");
    }

    private static Func<SceneStep, bool> IsSameAs(SceneStep step) => other => other.Entry == step.Entry && StepKind.Of(other) == StepKind.Of(step) && other.Text == step.Text
        && (step.Kind != SceneStepKind.Move || step.Position is [var x, var y, var z, ..] && other.Position is [var otherX, var otherY, var otherZ, ..]
            && Vector3.Distance(new Vector3(x, y, z), new Vector3(otherX, otherY, otherZ)) <= SamePlaceYards);
}
