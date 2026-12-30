using System.Collections.Generic;
using WDE.Common.Services;
using WDE.PacketViewer.Extraction.Extractors;
using WDE.PacketViewer.Mcp.SniffEvents;

namespace WDE.PacketViewer.Extraction.Drafts;

/// <summary>The actors which run away in fear, or are confused: an aura moves them, and no script.</summary>
public static class SceneFear
{
    /// <summary>A way which goes on so long after the aura is one of the creature: who is afraid goes from place to place.</summary>
    private const int LastHopMs = 5000;

    private readonly record struct FearedTime(string Actor, uint Spell, long FromMs, long ToMs);

    /// <param name="steps">of the scene, without these moves afterwards</param>
    /// <param name="events">of the sniff</param>
    /// <param name="startMs">when the scene starts in the sniff</param>
    /// <param name="spells">for their auras</param>
    public static IReadOnlyList<LeftOutSteps> RemoveMoves(List<SceneStep> steps, IReadOnlyList<SniffEvent> events, long startMs, IDbcSpellService spells)
    {
        var actors = new HashSet<string>();
        foreach (var step in steps)
            if (step is { Kind: SceneStepKind.Move, Actor: { } actor })
                actors.Add(actor);
        if (actors.Count == 0)
            return [];
        var feared = new List<FearedTime>();
        var lastOf = new Dictionary<(string Actor, uint Spell), int>();
        foreach (var e in events)
        {
            if (e is not { Guid: { } guid, Spell: { } spell, Type: SniffEventType.AuraApplied or SniffEventType.AuraRemoved } || !actors.Contains(guid) || !spells.IsFear(spell))
                continue;
            var isOn = lastOf.TryGetValue((guid, spell), out var last) && feared[last].ToMs >= e.TimeMs;
            if (e.Type == SniffEventType.AuraRemoved)
            {
                if (isOn)
                    feared[last] = feared[last] with { ToMs = e.TimeMs };
                continue;
            }
            // (not every sniff tells that it is over)
            var ends = e.DurationMs is { } duration ? e.TimeMs + duration : long.MaxValue;
            if (isOn)
                feared[last] = feared[last] with { ToMs = ends };
            else
            {
                lastOf[(guid, spell)] = feared.Count;
                feared.Add(new FearedTime(guid, spell, e.TimeMs, ends));
            }
        }

        var left = new List<LeftOutSteps>();
        foreach (var fear in feared)
            // (the steps of one moment have the time of its first packet)
            left.AddRange(LeftOutSteps.Remove(steps, s => s.Kind == SceneStepKind.Move && s.Actor == fear.Actor && s.Time + startMs is var at
                && at >= fear.FromMs - SceneBuilder.SameMomentMs && at < fear.ToMs && at + s.MovesMs - LastHopMs <= fear.ToMs,
                $"the aura of {spells.Named(fear.Spell)} makes it run around"));
        return left;
    }
}
