using System.Collections.Generic;
using System.Linq;

namespace WDE.PacketViewer.Extraction.Drafts;

/// <summary>Turns of creatures which are on their way, e.g. after a fight: a script which turns them would stop them.</summary>
public static class SceneTurns
{
    /// <summary>When it is that close to the end it can be there already.</summary>
    private const int ArrivesMs = 1000;

    /// <param name="steps">of the scene, without these turns afterwards</param>
    public static IReadOnlyList<LeftOutSteps> RemoveOnTheWay(List<SceneStep> steps)
    {
        var moves = steps.Where(s => s.Kind == SceneStepKind.Move).ToLookup(s => (s.Entry, s.Number, s.Actor));
        return LeftOutSteps.Remove(steps, s => s is { Kind: SceneStepKind.Turn, TargetsPlayer: false }
            && moves[(s.Entry, s.Number, s.Actor)].LastOrDefault(m => m.Time < s.Time) is { } move && s.Time < move.Time + move.MovesMs - ArrivesMs, "it only turns there and goes on");
    }

    /// <summary>A hit can turn who goes away with it.</summary>
    /// <param name="steps">of the scene, without these turns afterwards</param>
    public static IReadOnlyList<LeftOutSteps> RemoveBeforeDespawn(List<SceneStep> steps)
    {
        var gone = steps.Where(s => s is { Kind: SceneStepKind.Despawn, Actor: not null }).ToLookup(s => s.Actor);
        return LeftOutSteps.Remove(steps, s => s is { Kind: SceneStepKind.Turn, Actor: { } actor } && gone[actor].Any(d => d.Time - s.Time is >= 0 and <= SceneBuilder.SameMomentMs), "it goes away in the same moment");
    }
}
