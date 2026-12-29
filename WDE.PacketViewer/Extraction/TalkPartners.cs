using System;
using System.Collections.Generic;
using System.Linq;
using WDE.PacketViewer.Mcp.SniffEvents;

namespace WDE.PacketViewer.Extraction;

/// <summary>Finds creatures which talk with each other by gestures: they stand close together, and never both of them play one at the same time,
/// except when they nod together. Two timers would not do that.</summary>
/// <param name="sniffs">all of them</param>
/// <param name="creatures">in the sniffs</param>
internal sealed class TalkPartners(IReadOnlyList<SniffEventCollector> sniffs, IReadOnlyList<SniffedObject> creatures)
{
    private const float TalkYards = 5;
    /// <summary>One lets the other one finish.</summary>
    private const int TurnMs = 1200;
    /// <summary>In the same packet, or in the next one.</summary>
    private const int TogetherMs = 50;
    /// <summary>So often two independent ones would have met by chance: with fewer nothing is proven.</summary>
    private const double LeastMeetings = 4;

    private readonly ILookup<uint, SniffedObject> ofEntry = creatures.Where(c => c is { Position: not null, IsGameObject: false }).ToLookup(c => c.Entry);

    /// <returns>the clearest one, null = the creatures of the entry gesture alone</returns>
    public TalkPartner? Of(uint entry)
    {
        TalkPartner? best = null;
        var bestMeetings = LeastMeetings;
        foreach (var unit in ofEntry[entry])
            foreach (var other in creatures)
            {
                if (other == unit || other.IsGameObject || other.Map != unit.Map || other.Position is not { } at || Vector3.Distance(at, unit.Position!.Value) is not (<= TalkYards and var yards))
                    continue;
                foreach (var sniff in unit.Sightings.Select(s => s.Sniff).Distinct())
                    if (MeetingsWhenIndependent(EmotesOf(sniff, unit), EmotesOf(sniff, other)) is { } meetings && meetings > bestMeetings)
                        (best, bestMeetings) = (new TalkPartner(other.Entry, other.Name, yards, unit.GuidString, other.GuidString), meetings);
            }
        return best;
    }

    private List<long> EmotesOf(int sniff, SniffedObject unit) =>
        [.. sniffs[sniff].EventsByGuid[unit.GuidString].Where(e => e.Type == SniffEventType.Emote && e.InCombat != true).Select(e => e.TimeMs)];

    /// <param name="first">times of the gestures in ms, in order</param>
    /// <param name="second">the same of the other one</param>
    /// <returns>how often they would have played gestures at about the same time, null = they did</returns>
    internal static double? MeetingsWhenIndependent(IReadOnlyList<long> first, IReadOnlyList<long> second)
    {
        if (first.Count == 0 || second.Count == 0)
            return null;
        var (from, until) = (Math.Max(first[0], second[0]), Math.Min(first[^1], second[^1]));
        if (until <= from)
            return null;
        var there = second.Where(t => t >= from && t <= until).ToList();
        var own = first.Where(t => t >= from && t <= until).ToList();
        foreach (var time in own)
            foreach (var other in there)
                if (Math.Abs(time - other) is > TogetherMs and < TurnMs)
                    return null;
        return own.Count * (double)there.Count * 2 * (TurnMs - TogetherMs) / (until - from);
    }
}

/// <param name="Entry">of the other one</param>
/// <param name="Name">of the other one</param>
/// <param name="Yards">between them</param>
/// <param name="Unit">the guid of the one in the sniff</param>
/// <param name="Other">the guid of the other one</param>
internal readonly record struct TalkPartner(uint Entry, string? Name, float Yards, string Unit, string Other)
{
    public string Describe() => $"It talks by gestures with {Name} ({Entry}), {Yards:0.#} yd away ({Unit} and {Other}): they take turns, or nod in the same moment. " +
                                "One script has to play the gestures of both, e.g. a random one of several action lists: two timers of their own would not fit together";
}
