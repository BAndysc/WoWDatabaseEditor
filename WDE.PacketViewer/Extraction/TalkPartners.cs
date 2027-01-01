using System;
using System.Collections.Generic;
using System.Linq;
using WDE.PacketViewer.Extraction.Verification;
using WDE.PacketViewer.Mcp.SniffEvents;

namespace WDE.PacketViewer.Extraction;

/// <summary>Finds creatures which talk with each other by gestures: they stand close together, and never both of them play one at the same time,
/// except when they nod together. Two timers would not do that.</summary>
/// <param name="sniffs">all of them</param>
/// <param name="creatures">whose partners are looked for</param>
/// <param name="nameOf">an entry</param>
internal sealed class TalkPartners(IReadOnlyList<SniffEventCollector> sniffs, IReadOnlyList<SniffedObject> creatures, Func<uint, string?> nameOf)
{
    /// <summary>A creature which gestures or speaks.</summary>
    internal readonly record struct Speaker(string Guid, uint Entry, int Map, Vector3 At);

    /// <summary>Of each sniff. (The partner can be of an entry nobody asked for, so it is not among the creatures.)</summary>
    private readonly List<Speaker>[] speakers = [.. sniffs.Select(SpeakersOf)];

    private static List<Speaker> SpeakersOf(SniffEventCollector sniff)
    {
        var found = new List<Speaker>();
        foreach (var (guid, info) in sniff.Objects)
            if (info is { IsCreature: true, HomePosition: { } at } && (info.EventCounts.ContainsKey(SniffEventType.Emote) || info.EventCounts.ContainsKey(SniffEventType.Chat)))
                found.Add(new Speaker(info.Guid, info.Entry, MissingMaps.MapOf(guid, info), new Vector3(at[0], at[1], at[2])));
        return found;
    }

    private const float TalkYards = 5;
    /// <summary>One lets the other one finish.</summary>
    private const int TurnMs = 1200;
    /// <summary>In the same packet, or in the next one.</summary>
    private const int TogetherMs = 50;
    /// <summary>So often two independent ones would have met by chance: with fewer nothing is proven.</summary>
    private const double LeastMeetings = 4;
    /// <summary>What comes later is no answer any more.</summary>
    private const int LongestAnswerMs = 10000;
    /// <summary>The same step of a script comes so exactly.</summary>
    private const int SameDelayMs = 150;
    private const int FewestAnswers = 4;
    /// <summary>In percent, of all gestures.</summary>
    private const int MostAnswers = 75;
    /// <summary>In parts of one: so many of them may look like answers by chance.</summary>
    private const double ChanceOfAnswers = 0.25;

    private readonly ILookup<uint, SniffedObject> ofEntry = creatures.Where(c => c is { Position: not null, IsGameObject: false }).ToLookup(c => c.Entry);

    /// <summary>In percent, of the creatures of an entry: with many of them a pair fits by chance.</summary>
    private const int MostAnswer = 50;

    /// <returns>the clearest one, null = the creatures of the entry gesture alone</returns>
    public TalkPartner? Of(uint entry)
    {
        TalkPartner? best = null, answers = null, answered = null;
        var bestMeetings = LeastMeetings;
        var (gesturing, answering) = (0, 0);
        foreach (var unit in ofEntry[entry])
        {
            var isAnswering = false;
            foreach (var sniff in unit.Sightings.Select(s => s.Sniff).Distinct())
                foreach (var other in speakers[sniff])
                {
                    if (other.Guid == unit.GuidString || other.Map != unit.Map || Vector3.Distance(other.At, unit.Position!.Value) is not (<= TalkYards and var yards))
                        continue;
                    if (MeetingsWhenIndependent(EmotesOf(sniff, unit.GuidString), EmotesOf(sniff, other.Guid)) is { } meetings && meetings > bestMeetings)
                        (best, bestMeetings) = (new TalkPartner(other.Entry, nameOf(other.Entry), yards, unit.GuidString, other.Guid, TalkRole.TakesTurns) { Gestures = CountGestures(sniff, other.Guid), Clock = ClockOf([.. EmotesOf(sniff, unit.GuidString), .. EmotesOf(sniff, other.Guid)]) }, meetings);
                    if (!isAnswering && other.Entry != entry && AreAnswers(EmotesOf(sniff, unit.GuidString), DeedsOf(sniff, other.Guid)))
                    {
                        isAnswering = true;
                        answers ??= new TalkPartner(other.Entry, nameOf(other.Entry), yards, unit.GuidString, other.Guid, TalkRole.Answers);
                    }
                    if (answered == null && other.Entry != entry && AreAnswers(EmotesOf(sniff, other.Guid), DeedsOf(sniff, unit.GuidString)))
                        answered = new TalkPartner(other.Entry, nameOf(other.Entry), yards, unit.GuidString, other.Guid, TalkRole.IsAnswered);
                }
            if (isAnswering)
                ++answering;
            if (isAnswering || unit.Sightings.Exists(s => EmotesOf(s.Sniff, unit.GuidString).Count >= FewestAnswers))
                ++gesturing;
        }
        return answering > 0 && Amounts.IsAtLeast(answering, gesturing, MostAnswer) ? answers : best ?? answered;
    }

    /// <summary>The silent partners of a talk: they only answer it by gestures.</summary>
    /// <param name="sniff">which one it is</param>
    /// <param name="speaker">a guid</param>
    public IEnumerable<Speaker> WhoAnswers(int sniff, string speaker) => speakers[sniff].Find(s => s.Guid == speaker) is { Guid: not null } one
        ? speakers[sniff].Where(other => other.Guid != speaker && other.Entry != one.Entry && other.Map == one.Map && Vector3.Distance(other.At, one.At) <= TalkYards && AreAnswers(EmotesOf(sniff, other.Guid), DeedsOf(sniff, speaker))) : [];

    /// <summary>The last gesture with which one of them answers.</summary>
    /// <param name="sniff">which one it is</param>
    /// <param name="partners">of the one who speaks</param>
    /// <param name="lastLineMs">of the one who speaks</param>
    /// <returns>its packet, null = none comes after that line</returns>
    public int? LastAnswer(int sniff, IReadOnlyList<Speaker> partners, long lastLineMs) => partners.SelectMany(partner => sniffs[sniff].EventsByGuid[partner.Guid])
        .Where(e => e.Type == SniffEventType.Emote && e.TimeMs > lastLineMs && e.TimeMs - lastLineMs <= LongestAnswerMs).Max(e => (int?)e.Packet);

    /// <summary>All that it says, with and without words. (A line and its gesture are one.)</summary>
    private List<long> DeedsOf(int sniff, string guid) =>
        [.. sniffs[sniff].EventsByGuid[guid].Where(e => e.Type is SniffEventType.Emote or SniffEventType.Chat && e.InCombat != true).Select(e => e.TimeMs).Distinct()];

    /// <summary>Most of the gestures come exactly as long after something which the other one did as another gesture does.</summary>
    /// <param name="gestures">times in ms, in order</param>
    /// <param name="deeds">times of what the other one did, in order</param>
    internal static bool AreAnswers(IReadOnlyList<long> gestures, IReadOnlyList<long> deeds)
    {
        if (gestures.Count < FewestAnswers || deeds.Count < 2 || deeds[^1] <= deeds[0])
            return false;
        // (with so many deeds any gesture comes some time after one of them, and each of the deeds before it can be the one)
        // (the usual pause: for a part of the time they were out of sight)
        var pauses = deeds.Zip(deeds.Skip(1), (one, next) => next - one).Order().ToList();
        var frequency = 1.0 / Math.Max(1, pauses[pauses.Count / 2]);
        var chance = (gestures.Count - 1) * 2.0 * SameDelayMs * frequency * Math.Max(1, LongestAnswerMs * frequency);
        if (IsTimer(gestures))
            return false;
        if (chance > ChanceOfAnswers)
            return AreRoundsOfAnswers(gestures, deeds, pauses[pauses.Count / 2]);
        var delays = gestures.Select(g => deeds.Select(d => g - d).Where(delay => delay is > TogetherMs and <= LongestAnswerMs).ToList()).ToList();
        var answers = 0;
        for (int i = 0; i < delays.Count; ++i)
            if (delays[i].Exists(delay => delays.Where((_, other) => other != i).Any(others => others.Exists(d => Math.Abs(d - delay) <= SameDelayMs))))
                ++answers;
        return Amounts.IsAtLeast(answers, gestures.Count, MostAnswers);
    }

    /// <summary>A silence of so many usual pauses ends a round.</summary>
    private const int LongSilence = 3;
    /// <summary>That so many rounds begin so exactly after the other one is no chance.</summary>
    private const int LeastRounds = 3;

    /// <summary>Both gesture for a while and are silent for long, again and again: each time the one begins as long after the other one.</summary>
    /// <param name="gestures">times in ms, in order</param>
    /// <param name="deeds">times of what the other one did, in order</param>
    /// <param name="pause">the usual one of the other one</param>
    private static bool AreRoundsOfAnswers(IReadOnlyList<long> gestures, IReadOnlyList<long> deeds, long pause)
    {
        var (own, others) = (RoundsOf(gestures, pause), RoundsOf(deeds, pause));
        // (nobody knows when a round began which was seen only in part, but the other one was seen as long)
        var delays = own.Select(start => start - others.LastOrDefault(other => other < start, start)).Where(delay => delay is > TogetherMs and <= LongestAnswerMs).ToList();
        // (two timers which were seen a few times keep their distance as well: then the rounds of one are in step with each other)
        return delays.Count >= LeastRounds && delays.Count == own.Count && delays.Max() - delays.Min() <= SameDelayMs
            && others.Zip(others.Skip(1), (one, next) => (next - one) % pause).Any(rest => Math.Min(rest, pause - rest) > SameDelayMs);
    }

    /// <summary>When each of them begins.</summary>
    private static List<long> RoundsOf(IReadOnlyList<long> times, long pause) =>
        [.. times.Where((time, i) => i == 0 || time - times[i - 1] > pause * LongSilence)];

    /// <summary>Always the same pause: two such timers keep their distance as well.</summary>
    private static bool IsTimer(IReadOnlyList<long> times)
    {
        var first = times[1] - times[0];
        for (int i = 2; i < times.Count; ++i)
            if (Math.Abs(times[i] - times[i - 1] - first) > SameDelayMs)
                return false;
        return true;
    }

    private List<long> EmotesOf(int sniff, string guid) =>
        [.. sniffs[sniff].EventsByGuid[guid].Where(e => e.Type == SniffEventType.Emote && e.InCombat != true).Select(e => e.TimeMs)];

    /// <summary>In parts of one, on each side: when one of them was out of sight a gesture is missing.</summary>
    private const double StrayPauses = 0.05;
    private const int FewestPauses = 10;
    /// <summary>With more between the shortest and the longest pause it isn't one timer.</summary>
    private const int MostSpread = 3;

    /// <summary>One timer for the gestures of both, a random one of them is played each time.</summary>
    /// <param name="gestures">of both, in any order</param>
    /// <returns>its pauses, null = there is no such timer</returns>
    internal static TimeRange? ClockOf(IReadOnlyList<long> gestures)
    {
        var times = gestures.Order().ToList();
        var pauses = times.Zip(times.Skip(1), (one, next) => (int)(next - one)).Where(pause => pause > TogetherMs).Order().ToList();
        if (pauses.Count < FewestPauses)
            return null;
        // (a longer one is a round without a gesture, or they were out of sight)
        var tooLong = pauses[pauses.Count / 2] * LongSilence / 2;
        pauses.RemoveAll(pause => pause > tooLong);
        var strays = (int)(pauses.Count * StrayPauses);
        var (shortest, longest) = (pauses[strays], pauses[^(strays + 1)]);
        return longest <= shortest * MostSpread ? new TimeRange(shortest, longest) : null;
    }

    private IReadOnlyDictionary<uint, int> CountGestures(int sniff, string guid) =>
        sniffs[sniff].EventsByGuid[guid].Where(e => e is { Type: SniffEventType.Emote, Emote: > 0 } && e.InCombat != true).CountBy(e => (uint)e.Emote!.Value).ToDictionary();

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

internal enum TalkRole
{
    /// <summary>Nobody knows who begins.</summary>
    TakesTurns,
    /// <summary>It gestures always the same time after the other one said or did something.</summary>
    Answers,
    /// <summary>The other one does that.</summary>
    IsAnswered
}

/// <param name="Entry">of the other one</param>
/// <param name="Name">of the other one</param>
/// <param name="Yards">between them</param>
/// <param name="Unit">the guid of the one in the sniff</param>
/// <param name="Other">the guid of the other one</param>
/// <param name="Role">of the one, not of the other one</param>
internal readonly record struct TalkPartner(uint Entry, string? Name, float Yards, string Unit, string Other, TalkRole Role)
{
    /// <summary>The pauses between the gestures of both together, null = they have no common timer.</summary>
    public TimeRange? Clock { get; init; }
    /// <summary>The emotes of the other one, with how often it played them. null = not counted</summary>
    public IReadOnlyDictionary<uint, int>? Gestures { get; init; }

    public string DescribePair() => $"It talks by gestures with {Name} ({Entry}), {Yards:0.#} yd away ({Unit} and {Other}): one lets the other one finish, or they nod in the same moment.";

    public string Describe() => Role switch
    {
        TalkRole.Answers => $"Its gestures are answers to {Name} ({Entry}), {Yards:0.#} yd away ({Unit} and {Other}): they always come the same time after what that one says or does. " +
          "The script of that one has to play them, see sniff_scene_draft with both as actors: no timer of its own fits",
        TalkRole.IsAnswered => $"{Name} ({Entry}), {Yards:0.#} yd away, answers its gestures ({Unit} and {Other}): always the same time after what this one says or does. " +
          "The script of this one has to play both, see sniff_scene_draft with both as actors",
        _ => $"{DescribePair()} " +
             "One script has to play the gestures of both, e.g. a random one of several action lists: two timers of their own would not fit together" +
             (Clock is { } clock ? $". A gesture of one of them comes every {clock}: that is the timer" : "")
    };
}
