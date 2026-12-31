using System;
using System.Collections.Generic;
using System.Linq;
using WDE.PacketViewer.Extraction.Verification;

namespace WDE.PacketViewer.Extraction.Combat;

/// <summary>One cast of a creature on its own.</summary>
public readonly record struct TimedCast(uint Spell, long TimeMs);

/// <summary>One timer casts one of the spells each time.</summary>
/// <param name="Spells">the most frequent first</param>
/// <param name="Pauses">from any of them to the next one, in milliseconds</param>
public sealed record SpellChoice(IReadOnlyList<uint> Spells, IReadOnlyList<int> Pauses)
{
    /// <summary>The casts of one round, when they come in the same order again and again. Empty = it is random.</summary>
    public IReadOnlyList<uint> Round { get; init; } = [];
}

/// <summary>Finds the spells which share one timer: together they come regularly, each alone does not.</summary>
internal static class SpellChoices
{
    /// <summary>So many of them have to be frequent, then a rare one is one of them, too.</summary>
    internal const int EnoughFrequent = 2;
    private const int MinPauses = 8;
    private const int MinCasts = 3;
    /// <summary>The longest pause of the shared timer is so many times the shortest one. Two timers make short pauses, too.</summary>
    private const int MaxSpread = 2;
    /// <summary>With several timers two casts would come right after each other some time. When that never happens in so many pauses of so many spells, it is one timer, and it can be wider.</summary>
    private const int ManySpells = 3, ManyPauses = 20, NeverSoonerMs = 2000, MaxWideSpread = 4;
    /// <summary>The same for two spells: it takes more pauses, and none of them is shorter than so many percent of the usual one.</summary>
    private const int PausesOfTwo = 40, NeverSoonerPct = 50;
    /// <summary>In percent of the shared pauses: the ones of one spell alone are longer.</summary>
    private const int AloneIsLonger = 150;
    /// <summary>In percent: the same spell twice in a row. Without it nothing is random.</summary>
    private const int MinSameTwice = 10;
    /// <summary>Two spells in turns, never one of them twice: fewer pauses can be an accident.</summary>
    private const int MinTurns = 6;
    /// <summary>From the one to the other and back again: only one way is a sequence which something starts.</summary>
    private const int MinEachWay = 2;
    /// <summary>One of so many pauses at each end is no pause of the timer: something was not seen.</summary>
    private const int Outliers = 10;

    /// <param name="runs">the casts of one creature without a break, in the order of time</param>
    public static IReadOnlyList<SpellChoice> Find(IReadOnlyList<IReadOnlyList<TimedCast>> runs)
    {
        var spells = runs.SelectMany(run => run).CountBy(cast => cast.Spell).Where(s => s.Value >= MinCasts).OrderByDescending(s => s.Value).ThenBy(s => s.Key).Select(s => s.Key).ToList();
        if (spells.Count < 2)
            return [];
        if (ChoiceOf(runs, spells) is { } all)
            return [all];
        var found = new List<SpellChoice>();
        for (int i = 0; i < spells.Count; ++i)
            for (int j = i + 1; j < spells.Count; ++j)
                if (!found.Any(f => f.Spells.Contains(spells[i]) || f.Spells.Contains(spells[j])) && ChoiceOf(runs, [spells[i], spells[j]]) is { } pair)
                    found.Add(pair);
        return found;
    }

    private static SpellChoice? ChoiceOf(IReadOnlyList<IReadOnlyList<TimedCast>> runs, IReadOnlyList<uint> spells)
    {
        var together = new List<int>();
        var alone = spells.ToDictionary(spell => spell, _ => new List<int>());
        var last = new Dictionary<uint, long>();
        var (sameTwice, fromFirst) = (0, 0);
        foreach (var run in runs)
        {
            last.Clear();
            TimedCast? before = null;
            foreach (var cast in run)
            {
                if (!alone.TryGetValue(cast.Spell, out var pauses))
                    continue;
                if (before is { } previous)
                {
                    together.Add((int)(cast.TimeMs - previous.TimeMs));
                    if (previous.Spell == cast.Spell)
                        sameTwice++;
                    else if (previous.Spell == spells[0])
                        fromFirst++;
                }
                if (last.TryGetValue(cast.Spell, out var own))
                    pauses.Add((int)(cast.TimeMs - own));
                last[cast.Spell] = cast.TimeMs;
                before = cast;
            }
        }
        var isWide = spells.Count >= ManySpells ? together.Count >= ManyPauses && together.Min() >= NeverSoonerMs
            : together.Count >= PausesOfTwo && Amounts.IsAtLeast(together.Min(), together.Order().ElementAt(together.Count / 2), NeverSoonerPct);
        var takeTurns = spells.Count == 2 && sameTwice == 0 && together.Count >= MinTurns && Math.Min(fromFirst, together.Count - fromFirst) >= MinEachWay;
        if (!takeTurns && (together.Count < MinPauses || (!isWide || spells.Count < ManySpells) && !Amounts.IsAtLeast(sameTwice, together.Count, MinSameTwice) || sameTwice == together.Count))
            return null;
        var shared = WithoutOutliers(together);
        // (a creature seen for a short time does each of them only once)
        if (takeTurns)
            return shared.Max <= shared.Min * MaxSpread ? new SpellChoice(spells, together) { Round = spells } : null;
        if (shared.Max > shared.Min * (isWide ? MaxWideSpread : MaxSpread) || alone.Values.Any(pauses => pauses.Count == 0 ? !isWide : !Amounts.IsAtLeast(WithoutOutliers(pauses).Max, shared.Max, AloneIsLonger)))
            return null;
        return new SpellChoice(spells, together) { Round = RoundOf([.. runs.Select(run => run.Where(cast => alone.ContainsKey(cast.Spell)).Select(cast => cast.Spell).ToList())]) };
    }

    private const int LongestRound = 6;
    /// <summary>With fewer rounds it can be an accident.</summary>
    private const int MinRounds = 3;
    /// <summary>In percent of the casts: one can be out of sight.</summary>
    private const int InOrder = 85;

    private static IReadOnlyList<uint> RoundOf(IReadOnlyList<List<uint>> runs)
    {
        for (int length = 2; length <= LongestRound; ++length)
        {
            var (same, all) = (0, 0);
            foreach (var run in runs)
                for (int i = length; i < run.Count; ++i, ++all)
                    if (run[i] == run[i - length])
                        same++;
            if (all >= (MinRounds - 1) * length && Amounts.IsAtLeast(same, all, InOrder))
                return runs.MaxBy(run => run.Count)!.Take(length).ToList();
        }
        return [];
    }

    private static TimeRange WithoutOutliers(List<int> pauses)
    {
        var sorted = pauses.Order().ToList();
        var cut = sorted.Count / Outliers;
        return new TimeRange(sorted[cut], sorted[^(1 + cut)]);
    }
}
