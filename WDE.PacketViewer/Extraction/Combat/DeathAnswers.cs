using System;
using System.Collections.Generic;
using System.Linq;
using WDE.PacketViewer.Extraction.Drafts;
using WDE.PacketViewer.Extraction.Movement;
using WDE.PacketViewer.Extraction.Verification;
using WDE.PacketViewer.Mcp.SniffEvents;

namespace WDE.PacketViewer.Extraction.Combat;

/// <summary>Somebody died, and a creature next to it spoke.</summary>
/// <param name="Sniff">its index</param>
/// <param name="Death">the event</param>
/// <param name="Line">of the other one</param>
internal readonly record struct DeathAnswer(int Sniff, SniffEvent Death, SniffEvent Line)
{
    public long AfterMs => Line.TimeMs - Death.TimeMs;
}

/// <summary>Creatures which speak each time when a certain other one dies next to them, e.g. prisoners whose jailer is dead.</summary>
/// <param name="Dead">the entry of the other one</param>
/// <param name="Deaths">how many of them died next to one</param>
/// <param name="Answered">after so many of them it did something, not only a line</param>
/// <param name="Answers">the lines, in the order of time</param>
internal sealed record AnswersToDeath(uint Dead, int Deaths, int Answered, IReadOnlyList<DeathAnswer> Answers);

/// <summary>Finds creatures which wait for the death of somebody.</summary>
internal sealed class DeathAnswerFinder(IReadOnlyList<SniffEventCollector> sniffs)
{
    private const int LeastAnswers = 3;
    /// <summary>In percent of the deaths.</summary>
    private const int MostlyAnswered = 75;
    /// <summary>What comes later has another reason.</summary>
    private const int LatestMs = 6000;
    /// <summary>Between the shortest and the longest pause: it is always about the same one.</summary>
    private const int SpreadMs = 2500;
    /// <summary>In yards.</summary>
    private const float Nearby = 30;

    private readonly Dictionary<uint, AnswersToDeath?> found = new();
    private readonly ILookup<uint, (int Sniff, SniffEvent Line)> lines = sniffs.SelectMany((sniff, i) => sniff.Events.Where(IsLine).Select(e => (Sniff: i, Line: e))).ToLookup(l => l.Line.Entry!.Value);
    private readonly IReadOnlyList<IReadOnlyList<SniffEvent>> deaths = [.. sniffs.Select(s => (IReadOnlyList<SniffEvent>)[.. s.Events.Where(e => e is { Type: SniffEventType.Death, IsOfCreature: true, Guid: not null, Entry: not null })])];

    /// <param name="entry">of the creatures which speak</param>
    /// <returns>null = they don't wait for a death</returns>
    public AnswersToDeath? Of(uint entry) => found.TryGetValue(entry, out var known) ? known : found[entry] = Find(entry);

    /// <summary>What the creature waits for before one line.</summary>
    /// <returns>null = it is no such answer</returns>
    public SniffEvent? DeathBefore(uint entry, int sniff, int linePacket) => Of(entry)?.Answers.FirstOrDefault(a => a.Sniff == sniff && a.Line.Packet == linePacket).Death;

    /// <summary>The lines of all creatures which wait for a death.</summary>
    /// <param name="onlyEntry">null = all</param>
    public IReadOnlySet<SniffPacket> PacketsOf(uint? onlyEntry) => (onlyEntry is { } only ? [only] : lines.Select(l => l.Key))
        .SelectMany(entry => Of(entry)?.Answers ?? []).Select(a => new SniffPacket(a.Sniff, a.Line.Packet)).ToHashSet();

    private static bool IsLine(SniffEvent e) => e is { Type: SniffEventType.Chat, IsOfCreature: true, Guid: not null, Entry: not null, Text.Length: > 0, InCombat: not true };

    private AnswersToDeath? Find(uint entry)
    {
        var answers = new List<DeathAnswer>();
        foreach (var (sniff, line) in lines[entry])
            // (only the first line is the answer)
            if (ClosestDeath(sniff, line) is { } death && !IsAsked(sniff, line) && !answers.Exists(a => a.Sniff == sniff && a.Death == death))
                answers.Add(new DeathAnswer(sniff, death, line));
        if (answers.Count < LeastAnswers)
            return null;
        var ofOne = answers.GroupBy(a => a.Death.Entry!.Value).MaxBy(g => g.Count())!.ToList();
        if (ofOne.Count < LeastAnswers || ofOne.Max(a => a.AfterMs) - ofOne.Min(a => a.AfterMs) > SpreadMs)
            return null;
        var dead = ofOne[0].Death.Entry!.Value;
        var (all, answered) = CountDeaths(entry, dead);
        return Amounts.IsAtLeast(answered, all, MostlyAnswered) ? new AnswersToDeath(dead, all, answered, ofOne) : null;
    }

    /// <summary>The player clicks on the speaker itself right before, and by chance somebody died as well.</summary>
    private bool IsAsked(int sniff, SniffEvent line) => sniffs[sniff].EventsByGuid[line.Guid!].Any(e => e.Type is (SniffEventType.PlayerSpellClick or SniffEventType.GossipSelect) && e.TimeMs <= line.TimeMs && line.TimeMs - e.TimeMs <= LatestMs);

    private SniffEvent? ClosestDeath(int sniff, SniffEvent line)
    {
        SniffEvent? closest = null;
        var yards = Nearby;
        ScenePosition? place = null;
        for (int i = deaths[sniff].FirstAt(line.TimeMs - LatestMs); i < deaths[sniff].Count && deaths[sniff][i].Packet < line.Packet; ++i)
            if (deaths[sniff][i] is var death && death.Entry != line.Entry && PlaceOf(sniff, death.Guid!, death.TimeMs) is { } at && (place ??= PlaceOf(sniff, line.Guid!, line.TimeMs))?.DistanceTo(at) is { } far && far <= yards)
                (closest, yards) = (death, far);
        return closest;
    }

    /// <returns>how many died next to a creature of the entry, and after how many of them that one did something new</returns>
    private (int All, int Answered) CountDeaths(uint entry, uint dead)
    {
        var (all, answered) = (0, 0);
        for (int i = 0; i < sniffs.Count; ++i)
        {
            var others = sniffs[i].ObjectsByGuid().Values.Where(o => o.IsCreature && o.Entry == entry).ToList();
            foreach (var death in deaths[i].Where(d => d.Entry == dead))
            {
                if (PlaceOf(i, death.Guid!, death.TimeMs) is not { } at)
                    continue;
                var closest = others.Where(o => o.FirstPacket < death.Packet && IsInSight(i, o.Guid, death)).Select(o => (o.Guid, Yards: PlaceOf(i, o.Guid, death.TimeMs)?.DistanceTo(at) ?? float.MaxValue)).Where(o => o.Yards <= Nearby)
                    .OrderBy(o => o.Yards).FirstOrDefault().Guid;
                if (closest == null)
                    continue;
                ++all;
                if (sniffs[i].EventsByGuid[closest].Any(e => e.TimeMs > death.TimeMs && e.TimeMs - death.TimeMs <= LatestMs && e.Type is SniffEventType.Chat or SniffEventType.Move or SniffEventType.Despawn))
                    ++answered;
            }
        }
        return (all, answered);
    }

    private bool IsInSight(int sniff, string guid, SniffEvent death)
    {
        var isInSight = false;
        foreach (var e in sniffs[sniff].EventsByGuid[guid])
        {
            if (e.Packet > death.Packet)
                break;
            isInSight = e.Type is not (SniffEventType.OutOfRange or SniffEventType.Despawn or SniffEventType.Death);
        }
        return isInSight;
    }

    private ScenePosition? PlaceOf(int sniff, string guid, long timeMs) => ActorWay.PlaceOf([.. sniffs[sniff].EventsByGuid[guid]], guid, timeMs);
}
