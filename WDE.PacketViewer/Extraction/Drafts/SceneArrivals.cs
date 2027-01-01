using System.Collections.Generic;
using System.Linq;
using WDE.PacketViewer.Mcp.SniffEvents;

namespace WDE.PacketViewer.Extraction.Drafts;

/// <summary>Finds the actors which start on their own when a spell summons them: a signal of another actor at a fixed time could come before they are there.</summary>
public static class SceneArrivals
{
    /// <summary>What comes later has another reason.</summary>
    private const int SoonMs = 10_000;
    /// <summary>The same step of another one can come so much later.</summary>
    private const int ToleranceMs = 3000;
    /// <summary>The first line of a creature can come so long before the packet in which it appears.</summary>
    private const int EarlyMs = 500;
    /// <summary>In percent of the summons: when fewer do it, the scene is the reason.</summary>
    private const int Usual = 75;

    /// <summary>Tells the first step of these actors about it.</summary>
    /// <param name="steps">of the scene, in their order</param>
    /// <param name="events">of the sniff</param>
    /// <param name="actors">the guids, the main one first</param>
    /// <param name="objects">all of the sniff by the guid</param>
    public static void Mark(IReadOnlyList<SceneStep> steps, IReadOnlyList<SniffEvent> events, IReadOnlyList<string> actors, IReadOnlyDictionary<string, SniffObjectInfo> objects)
    {
        var ofScript = steps.Select(s => s.SummonedActor).OfType<string>().ToHashSet();
        foreach (var actor in actors.Skip(1))
            if (objects[actor] is { IsSummon: true } info && !ofScript.Contains(actor) && actors.Count(a => objects[a].Entry == info.Entry) == 1
                && steps.FirstOrDefault(s => s.Actor == actor) is { AppearedAt: { } appeared, Hit: null } first && first.Time - appeared is >= -EarlyMs and <= SoonMs and var delay
                && (first.Kind == SceneStepKind.Follow || DoAll(info.Entry, first, delay + ToleranceMs, events)))
                first.StartsWithSummon = true;
    }

    /// <summary>Whoever of the entry is summoned does the same then.</summary>
    private static bool DoAll(uint entry, SceneStep step, long within, IReadOnlyList<SniffEvent> events)
    {
        var (all, same) = (0, 0);
        var waiting = new Dictionary<string, long>();
        var early = new Dictionary<string, long>();
        foreach (var e in events)
        {
            if (e.Entry != entry || e.Guid == null)
                continue;
            if (e.Type == SniffEventType.Spawn)
            {
                ++all;
                if (early.TryGetValue(e.Guid, out var before) && e.TimeMs - before <= EarlyMs)
                    ++same;
                else
                    waiting[e.Guid] = e.TimeMs + within;
            }
            else if (SceneBuilder.KindOf(e) != step.Kind || step.Kind == SceneStepKind.Cast && e.Spell != step.Id)
                continue;
            else if (waiting.Remove(e.Guid, out var until))
            {
                if (e.TimeMs <= until)
                    ++same;
            }
            else
                early[e.Guid] = e.TimeMs;
        }
        return Amounts.IsAtLeast(same, all, Usual);
    }
}
