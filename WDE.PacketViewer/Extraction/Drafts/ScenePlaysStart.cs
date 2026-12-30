using System;
using System.Collections.Generic;
using System.Linq;
using WDE.PacketViewer.Extraction.Verification;
using WDE.PacketViewer.Mcp.SniffEvents;
using WowPacketParser.Proto;

namespace WDE.PacketViewer.Extraction.Drafts;

/// <summary>What a line follows with the same pause nearly every time it is said, by any creature of the entry.</summary>
/// <param name="Example">the event before the line of the scene</param>
/// <param name="After">from the event to the line, in milliseconds</param>
/// <param name="Plays">in how many of the plays</param>
public sealed record ScenePlaysStart(SniffEvent Example, TimeRange After, int Plays)
{
    /// <summary>The start of the server's timers differs by that much.</summary>
    private const int SpreadMs = 400;
    private const int LongestPauseMs = 10_000;
    /// <summary>For the start of the draft, which can be long before the line.</summary>
    private const int LongestStartMs = 60_000;
    /// <summary>Several creatures say it together.</summary>
    private const int SamePlayMs = 5000;
    private const int EnoughPlays = 2;
    /// <summary>Lines at once are said together, none of them is the start of the other.</summary>
    private const int ShortestAnswerMs = 500;

    /// <summary>What tells an event from the others.</summary>
    private readonly record struct Signature(SniffEventType Type, UniversalHighGuid? Who, uint? Entry, uint? Spell, uint? Id, uint? Quest)
    {
        public static Signature Of(SniffEvent e) => new(e.Type, e.ObjectType, e.Entry, e.Spell, e.Id, e.Quest);
    }

    /// <summary>All times when creatures of the entry say the line, the ones at once are one play.</summary>
    /// <returns>their first moments</returns>
    public static List<long> PlaysOf(IReadOnlyList<SniffEvent> events, uint entry, string line)
    {
        var plays = new List<long>();
        long? last = null;
        foreach (var e in events)
            if (e.Type == SniffEventType.Chat && e.Entry == entry && e.Text == line)
            {
                if (last == null || e.TimeMs - last > SamePlayMs)
                    plays.Add(e.TimeMs);
                last = e.TimeMs;
            }
        return plays;
    }

    /// <summary>The start happens before every play, with the same pause.</summary>
    /// <param name="events">of the sniff</param>
    /// <param name="trigger">the start of the draft</param>
    /// <param name="plays">when the line is said</param>
    /// <returns>the pauses, null = it is missing before one of the plays</returns>
    public static TimeRange? PausesOf(IReadOnlyList<SniffEvent> events, SceneTrigger trigger, IReadOnlyList<long> plays)
    {
        var pauses = new List<int>();
        foreach (var play in plays)
        {
            SniffEvent? last = null;
            for (int i = events.FirstAt(play - LongestStartMs); i < events.Count && events[i].TimeMs <= play; ++i)
                if (SceneTrigger.Of(events[i])?.Cause == trigger.Cause)
                    last = events[i];
            if (last == null)
                return null;
            pauses.Add((int)(play - last.TimeMs));
        }
        return TimeRange.Of(pauses);
    }

    public static bool IsConstant(TimeRange pauses) => pauses.Max - pauses.Min <= SpreadMs;

    /// <summary>The events which come before the first of the plays and most of the others with the same pause, and hardly ever without one. (The same line can be said for another reason, too.)</summary>
    /// <param name="events">of the sniff</param>
    /// <param name="entry">who says the line: what it does itself is no start</param>
    /// <param name="plays">when the line is said, the one of the scene first</param>
    /// <returns>what players do first, then the latest</returns>
    public static List<ScenePlaysStart> Find(IReadOnlyList<SniffEvent> events, uint entry, IReadOnlyList<long> plays)
    {
        if (plays.Count < EnoughPlays)
            return [];
        var candidates = new Dictionary<Signature, List<SniffEvent>>();
        foreach (var e in Before(events, plays[0]))
            if (CanStart(e, entry) && !(e.Type == SniffEventType.Chat && plays[0] - e.TimeMs < ShortestAnswerMs))
            {
                if (!candidates.TryGetValue(Signature.Of(e), out var same))
                    candidates[Signature.Of(e)] = same = [];
                same.Add(e);
            }
        var found = new List<ScenePlaysStart>();
        foreach (var (signature, examples) in candidates)
        {
            // it happens all the time, so also before the plays
            var times = events.Count(e => Signature.Of(e) == signature);
            foreach (var example in examples)
            {
                var pause = (int)(plays[0] - example.TimeMs);
                List<int> pauses = [pause];
                foreach (var play in plays.Skip(1))
                    if (Before(events, play).Where(e => Signature.Of(e) == signature).Select(e => (int?)(play - e.TimeMs)).MinBy(p => Math.Abs(p!.Value - pause)) is { } other && Math.Abs(other - pause) <= SpreadMs)
                        pauses.Add(other);
                if (pauses.Count >= EnoughPlays && pauses.Count * 2 > plays.Count && times <= pauses.Count * 2 && TimeRange.Of(pauses) is { } after && IsConstant(after))
                    found.Add(new ScenePlaysStart(example, after, pauses.Count));
            }
        }
        return [.. found.OrderByDescending(f => f.Example.ObjectType == UniversalHighGuid.Player).ThenBy(f => f.After.Min)];
    }

    private static IEnumerable<SniffEvent> Before(IReadOnlyList<SniffEvent> events, long play)
    {
        for (int i = events.FirstAt(play - LongestPauseMs); i < events.Count && events[i].TimeMs <= play; ++i)
            yield return events[i];
    }

    private static bool CanStart(SniffEvent e, uint entry) => e.Entry != entry && e.Type is SniffEventType.SpellCast or SniffEventType.VehicleEnter or SniffEventType.VehicleExit
        or SniffEventType.Death or SniffEventType.Spawn or SniffEventType.Chat || SceneTrigger.Of(e) is { Kind: not SceneTriggerKind.Spawn };
}
