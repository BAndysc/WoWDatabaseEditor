using System.Collections.Generic;
using System.Linq;
using WDE.PacketViewer.Mcp.SniffEvents;

namespace WDE.PacketViewer.Extraction.Drafts;

/// <summary>A creature which was summoned in the scene dies.</summary>
/// <param name="Entry">of the dead one</param>
/// <param name="Actor">its guid</param>
/// <param name="Time">from the start of the scene</param>
public readonly record struct SceneDeath(uint Entry, string Actor, long Time);

/// <summary>Finds the steps for which the actor waits until the one it summoned is dead: a fight takes another time in each play.</summary>
public static class SceneDeaths
{
    /// <summary>The actor goes on that soon.</summary>
    private const int GoesOnMs = 10000;

    /// <summary>Who dies in the scene is a corpse from then on, and that goes on its own: with a timer the draft would take a living one away when the fight is longer.</summary>
    /// <param name="steps">of the scene, the ones of corpses are removed</param>
    /// <param name="events">of the sniff</param>
    /// <param name="sceneStart">the time of the first step in the sniff</param>
    public static List<LeftOutSteps> RemoveCorpses(List<SceneStep> steps, IReadOnlyList<SniffEvent> events, long sceneStart)
    {
        var left = new List<LeftOutSteps>();
        foreach (var gone in steps.Where(s => s is { Kind: SceneStepKind.Despawn, Actor: not null }).ToList())
        {
            SniffEvent? death = null;
            for (int i = events.FirstAt(sceneStart + SceneBuilder.SameMomentMs); i < events.Count && events[i].TimeMs <= sceneStart + gone.Time; ++i)
                if (events[i].Guid == gone.Actor)
                    death = events[i].Type switch { SniffEventType.Death => events[i], SniffEventType.Spawn => null, _ => death };
            if (death == null)
                continue;
            steps.Remove(gone);
            left.Add(new LeftOutSteps(gone.Entry, 1, "despawn", gone.Packet, $"it died {(sceneStart + gone.Time - death.TimeMs).Seconds()} before (packet {death.Packet}): only its corpse goes. " +
                "When the corpse must not stay longer, despawn it from the event of its death"));
        }
        return left;
    }

    /// <param name="death">for which the actor waits</param>
    /// <param name="waits">false = the draft can't do it</param>
    public static string Describe(SceneDeath death, bool waits) => waits
        ? $"{death.Entry} dies at {death.Time} ms: the draft goes on when it is dead, not after a fixed time"
        : DraftQuestion.Of($"{death.Entry} dies at {death.Time} ms: the draft goes on at a fixed time. Start what comes after it from the event of the death");

    /// <summary>Tells the first step of the summoner after the death about it.</summary>
    /// <param name="steps">of the scene, in their order</param>
    /// <param name="events">of the sniff</param>
    /// <param name="sceneStart">the time of the first step in the sniff</param>
    public static void Mark(IReadOnlyList<SceneStep> steps, IReadOnlyList<SniffEvent> events, long sceneStart)
    {
        var summons = steps.Where(s => s is { Kind: SceneStepKind.Summon, SummonedActor: not null }).DistinctBy(s => s.SummonedActor).ToDictionary(s => s.SummonedActor!);
        if (summons.Count == 0)
            return;
        var deaths = events.Where(e => e.Type == SniffEventType.Death && e.TimeMs >= sceneStart && e.Guid != null && summons.ContainsKey(e.Guid)).DistinctBy(e => e.Guid)
            .Select(e => new SceneDeath(e.Entry!.Value, e.Guid!, e.TimeMs - sceneStart)).ToList();
        foreach (var death in deaths)
        {
            var summon = summons[death.Actor];
            // (the event does not tell which one of them is dead)
            if (summons.Values.Count(s => s.Id == summon.Id) > 1
                || steps.FirstOrDefault(s => s.Actor == summon.Actor && s.Time >= death.Time) is not { } next || next.Time > death.Time + GoesOnMs
                || deaths.Any(other => other != death && other.Time <= next.Time && other.Time > (steps.LastOrDefault(s => s.Actor == summon.Actor && s.Time < next.Time)?.Time ?? 0)))
                continue;
            next.After = death;
        }
    }
}
