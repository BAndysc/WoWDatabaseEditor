using System.Collections.Generic;
using System.Linq;
using WDE.PacketViewer.Extraction.Verification;

namespace WDE.PacketViewer.Extraction.Combat;

/// <summary>An action which comes several times in a row, then the creature rests, again and again, e.g. four blows of an axe: one timer for the round, and not one for each blow.</summary>
/// <param name="Times">in one round</param>
/// <param name="Between">two of the same round</param>
/// <param name="Rest">from the last of a round to the first of the next one</param>
/// <param name="Seen">whole rounds</param>
internal readonly record struct ActionRounds(int Times, TimeRange Between, TimeRange Rest, int Seen)
{
    /// <summary>In percent: the shortest rest and the longest pause of a round.</summary>
    private const int ClearlyLonger = 180;
    /// <summary>A round is even: the longest of its pauses is so many times the shortest one, not more.</summary>
    private const int EvenSpread = 2;
    /// <summary>The same for the rests, longer ones are interruptions.</summary>
    private const int RestSpread = 3;
    /// <summary>Whole ones, fewer can be chance.</summary>
    private const int EnoughRounds = 5;
    /// <summary>In percent of the whole rounds: they have the same length.</summary>
    private const int MostRounds = 60;
    /// <summary>One of so many pauses.</summary>
    private const int LatePackets = 20;
    /// <summary>In percent of the rests.</summary>
    private const int FewInterruptions = 20;

    /// <summary>The steps of a round are shorter than the ones for which half seconds are enough.</summary>
    private const int StepMs = 100;

    /// <summary>The pause from the start of a round to its step.</summary>
    /// <param name="step">0 = the first one</param>
    public int DelayOf(int step) => step * ((Between.Middle + StepMs / 2) / StepMs * StepMs);

    /// <summary>From the start of a round to the start of the next one.</summary>
    public TimeRange Cycle => new(DelayOf(Times - 1) + Rest.Min, DelayOf(Times - 1) + Rest.Max);

    /// <param name="series">the pauses while a creature was in sight and did nothing else</param>
    /// <returns>null = the action has one timer, or none</returns>
    public static ActionRounds? Find(IReadOnlyCollection<IReadOnlyList<int>> series)
    {
        List<int> sorted = [.. series.SelectMany(p => p).Order()];
        if (Border(sorted) is not { } border)
            return null;
        var (between, rests) = (sorted[..border], sorted[border..]);
        // (a packet which comes late makes one pause longer and the next one shorter)
        between = between[(between.Count / LatePackets)..^(between.Count / LatePackets)];
        List<int> usualRests = [.. rests.TakeWhile(r => r <= rests[0] * RestSpread)];
        if (between[^1] > between[0] * EvenSpread || Amounts.IsAtLeast(rests.Count - usualRests.Count, rests.Count, FewInterruptions))
            return null;
        List<int> lengths = [.. series.SelectMany(p => LengthsOf(p, rests[0]))];
        if (lengths.Count < EnoughRounds)
            return null;
        var usual = lengths.CountBy(l => l).MaxBy(l => l.Value);
        return usual.Key > 1 && Amounts.IsAtLeast(usual.Value, lengths.Count, MostRounds)
            ? new ActionRounds(usual.Key, new TimeRange(between[0], between[^1]), new TimeRange(usualRests[0], usualRests[^1]), lengths.Count) : null;
    }

    /// <summary>The first of the rests: where the pauses make a leap. (A later one is made by interruptions.)</summary>
    private static int? Border(List<int> sorted)
    {
        for (int i = 1; i < sorted.Count; ++i)
            if (i >= sorted.Count / LatePackets && Amounts.IsAtLeast(sorted[i], sorted[i - 1], ClearlyLonger))
                return i;
        return null;
    }

    /// <summary>Only the rounds between two rests: nobody saw the start of the first one, or the end of the last one.</summary>
    private static IEnumerable<int> LengthsOf(IReadOnlyList<int> pauses, int shortestRest)
    {
        int? length = null;
        foreach (var pause in pauses)
            if (pause < shortestRest)
                length++;
            else
            {
                if (length is { } whole)
                    yield return whole;
                length = 1;
            }
    }
}
