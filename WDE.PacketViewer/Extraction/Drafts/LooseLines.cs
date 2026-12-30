using System;
using System.Collections.Generic;
using System.Linq;
using WDE.PacketViewer.Extraction.Verification;
using WDE.PacketViewer.Mcp.SniffEvents;

namespace WDE.PacketViewer.Extraction.Drafts;

/// <summary>A line which comes after another one of the same creature, but not each time, or not with the same pause: something else makes the creature say it.</summary>
/// <param name="Line">the step</param>
/// <param name="Before">the line before it</param>
/// <param name="Said">how many times it came after that one</param>
/// <param name="Plays">how many times the creatures stayed long enough after that one</param>
/// <param name="After">the pauses between the two</param>
public sealed record LooseLine(SceneStep Line, SceneStep Before, int Said, int Plays, TimeRange After)
{
    /// <summary>With fewer plays it can be chance.</summary>
    private const int EnoughPlays = 5;
    /// <summary>In percent of the plays.</summary>
    private const int Seldom = 25;

    /// <summary>A script which says it each time after the pause is wrong in nearly all plays.</summary>
    public bool IsSeldom => Plays >= EnoughPlays && !Amounts.IsAtLeast(Said, Plays, Seldom);

    public string Describe() => $"'{Line.Text}' came after '{Before.Text}' in {Said} of {Plays} plays" + (Said > 1 ? $", {After} after it" : "") +
                                ": a script waits the same time in every play, so rather it has a reason of its own";
}

/// <summary>Compares the pauses between the lines of a scene with all other times when creatures of the entry say them.</summary>
/// <param name="all">the events in the order of time</param>
/// <param name="events">the same, by the guid of who does it</param>
internal sealed class LooseLineFinder(IReadOnlyList<SniffEvent> all, ILookup<string, SniffEvent> events)
{
    /// <summary>After the line before it a creature has so much time to say it, at least.</summary>
    private const int LeastWindowMs = 30_000;
    /// <summary>The same, compared with the pause in the scene.</summary>
    private const int WindowOfPause = 3;
    /// <summary>In percent, and at least the time: a pause which differs more is none of a script.</summary>
    private const int OtherPausePct = 200, OtherPauseMs = 2000;
    private const int FewestPauses = 3;

    /// <param name="steps">of the scene, in the order of time</param>
    public IEnumerable<LooseLine> Find(IReadOnlyList<SceneStep> steps)
    {
        foreach (var ofActor in steps.Where(s => s is { Kind: SceneStepKind.Talk, Actor: not null, Text.Length: > 0 }).GroupBy(s => s.Actor))
            foreach (var (before, line) in ofActor.Zip(ofActor.Skip(1)))
                // (what it waits for is known, and what it says again and again has a timer)
                if (line.Time > before.Time && line.Text != before.Text && !steps.Any(s => s.Actor == ofActor.Key && s.Time > before.Time && s.Time <= line.Time && (s.Hit != null || s.After != null)) && Compare(before, line) is { } loose)
                    yield return loose;
    }

    private LooseLine? Compare(SceneStep before, SceneStep line)
    {
        var window = Math.Max(LeastWindowMs, (line.Time - before.Time) * WindowOfPause);
        var (pauses, silent) = (new List<int>(), new List<long>());
        foreach (var guid in all.Where(e => IsSaid(e, before)).Select(e => e.Guid!).Distinct())
        {
            SniffEvent? said = null;
            foreach (var e in events[guid])
            {
                if (said != null && e.TimeMs - said.TimeMs > window)
                {
                    silent.Add(window);
                    said = null;
                }
                if (said != null && IsSaid(e, line))
                    pauses.Add((int)(e.TimeMs - said.TimeMs));
                else if (said != null && e.Type == SniffEventType.Despawn)
                    silent.Add(e.TimeMs - said.TimeMs);
                // (another line can be said instead of it, at random. Out of sight nobody hears it)
                else if (e.Type is not (SniffEventType.OutOfRange or SniffEventType.Death or SniffEventType.CombatEnter) && (e.Type != SniffEventType.Chat || string.IsNullOrEmpty(e.Text)))
                    continue;
                said = IsSaid(e, before) ? e : null;
            }
        }
        if (TimeRange.Of(pauses) is not { } after)
            return null;
        // (who was gone before did not have the time for it)
        var loose = new LooseLine(line, before, pauses.Count, pauses.Count + silent.Count(time => time >= after.Min), after);
        var differs = pauses.Count >= FewestPauses && after.Length >= OtherPauseMs && Amounts.IsAtLeast(after.Max, after.Min, OtherPausePct);
        return differs || loose.IsSeldom ? loose : null;
    }

    private static bool IsSaid(SniffEvent e, SceneStep line) => e is { Type: SniffEventType.Chat, Guid: not null } && e.Entry == line.Entry && e.Text == line.Text;

    /// <summary>Takes a line out of the scene, with all what comes with it.</summary>
    /// <param name="steps">loses them</param>
    /// <param name="loose">of these steps</param>
    /// <returns>what was taken out: all after the longest pause between the two lines</returns>
    public static IReadOnlyList<SceneStep> CutAt(List<SceneStep> steps, LooseLine loose)
    {
        var times = steps.Select(s => s.Time).Where(time => time >= loose.Before.Time && time <= loose.Line.Time).Distinct().Order().ToList();
        var from = times.Zip(times.Skip(1)).MaxBy(pause => pause.Second - pause.First).Second;
        List<SceneStep> rest = [.. steps.Where(s => s.Time >= from)];
        steps.RemoveAll(rest.Contains);
        return rest;
    }
}
