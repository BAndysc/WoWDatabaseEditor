using System;
using System.Collections.Generic;
using System.Linq;
using WDE.PacketViewer.Mcp.SniffEvents;

namespace WDE.PacketViewer.Extraction;

/// <summary>A creature does several things in the same order again and again, always with the same pauses: one list which begins again, and no timers.</summary>
/// <param name="PeriodMs">from one round to the next one</param>
/// <param name="Rounds">how many were seen, at least in part</param>
/// <param name="Steps">different things in each of them</param>
/// <param name="FromPacket">where one round begins</param>
/// <param name="ToPacket">where the same one ends</param>
public sealed record RepeatedRound(int PeriodMs, int Rounds, int Steps, int FromPacket, int ToPacket)
{
    /// <summary>With fewer it can be two timers which happen to be alike.</summary>
    private const int LeastSteps = 4;
    private const int LeastRounds = 2;
    /// <summary>In percent of what is done again: the rest comes several times in one round.</summary>
    private const int MostDeeds = 60;
    /// <summary>A shorter one is a timer with some followers.</summary>
    private const int LeastPeriodMs = 20_000;
    /// <summary>What comes closer to each other is one step.</summary>
    private const int SameStepMs = 500;
    /// <summary>In percent of the period.</summary>
    private const int Spread = 6;

    private readonly record struct Deed(SniffEventType Type, int? Emote, uint? Sound, uint? Spell, string? Text);

    private readonly record struct Pulse(int PeriodMs, List<SniffEvent> Times);

    /// <param name="events">of one creature, in the order of time</param>
    public static RepeatedRound? Find(IEnumerable<SniffEvent> events)
    {
        var all = events.Where(IsDeed).ToList();
        var deeds = all.GroupBy(e => new Deed(e.Type, e.Emote, e.Sound, e.Spell, e.Text)).Where(g => g.Count() >= LeastRounds).Select(g => PulseOf([.. g])).ToList();
        var pulses = deeds.OfType<Pulse>().ToList();
        List<Pulse> best = [];
        foreach (var pulse in pulses)
        {
            var alike = pulses.Where(p => Math.Abs(p.PeriodMs - pulse.PeriodMs) * 100L <= pulse.PeriodMs * (long)Spread).ToList();
            if (alike.Count > best.Count)
                best = alike;
        }
        if (best.Count < LeastSteps || !Amounts.IsAtLeast(best.Count, deeds.Count, MostDeeds))
            return null;
        var period = best.ConvertAll(p => p.PeriodMs).Order().ElementAt(best.Count / 2);
        // the first of them which was seen from its beginning: all others come before it is over
        var first = best.SelectMany(p => p.Times).MinBy(e => e.TimeMs)!;
        var round = best.SelectMany(p => p.Times).Where(e => e.TimeMs >= first.TimeMs && e.TimeMs < first.TimeMs + period * (100L - Spread) / 100).OrderBy(e => e.TimeMs).ToList();
        var steps = 0;
        var last = long.MinValue / 2;
        foreach (var step in round)
        {
            if (step.TimeMs - last > SameStepMs)
                ++steps;
            last = step.TimeMs;
        }
        // (what comes several times in the round is a part of it as well)
        var end = all.Last(e => e.TimeMs < first.TimeMs + period - SameStepMs);
        return steps < LeastSteps ? null : new RepeatedRound(period, best.Max(p => p.Times.Count), steps, first.Packet, end.Packet);
    }

    private static bool IsDeed(SniffEvent e) => e.InCombat != true && e.Type is SniffEventType.Emote or SniffEventType.ObjectSound or SniffEventType.Sound or SniffEventType.SpellCast or SniffEventType.Chat;

    /// <returns>null = it comes at different times, or several times in one round</returns>
    private static Pulse? PulseOf(List<SniffEvent> times)
    {
        var pauses = times.Zip(times.Skip(1), (a, b) => (int)(b.TimeMs - a.TimeMs)).Order().ToList();
        var period = pauses[0];
        // (while the player was away some rounds were not seen)
        return period >= LeastPeriodMs && pauses.TrueForAll(p => p * 100L <= period * (100L + Spread) || p >= period * 2L * (100 - Spread) / 100) ? new Pulse(period, times) : null;
    }

    public string Describe() => $"It does the same things again every {PeriodMs.Seconds()} (seen {Rounds} times, not always all of it), with the same pauses: one list which begins again does all of it, and no timers. " +
                                $"One round is in the packets {FromPacket} - {ToPacket}: sniff_scene_draft with this range has the steps";
}
