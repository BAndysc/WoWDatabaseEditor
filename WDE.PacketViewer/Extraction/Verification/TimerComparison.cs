using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Serialization;
using WDE.PacketViewer.Extraction.Drafts;

namespace WDE.PacketViewer.Extraction.Verification;

/// <summary>Milliseconds.</summary>
public readonly record struct TimeRange(int Min, int Max)
{
    public static TimeRange? Of(IReadOnlyCollection<int> samples) => samples.Count == 0 ? null : new TimeRange(samples.Min(), samples.Max());

    [JsonIgnore]
    public int Middle => (int)(((long)Min + Max) / 2);
    [JsonIgnore]
    public long Length => (long)Max - Min;
    public TimeRange Later(TimeRange by) => new(Min + by.Min, Max + Math.Max(by.Min, by.Max));
    public TimeRange Later(int milliseconds) => Later(new TimeRange(milliseconds, milliseconds));

    /// <summary>Less is shown in milliseconds: seconds by mistake are easy to see then.</summary>
    private const int ShortMs = 100;

    public override string ToString() => Max is > 0 and < ShortMs ? Min == Max ? $"{Min} ms" : $"{Min} - {Max} ms" : Min.Seconds() == Max.Seconds() ? Min.Seconds() : $"{Min / (float)Amounts.MsPerSecond:0.#} - {Max.Seconds()}";
}

/// <summary>Of many times, in milliseconds.</summary>
/// <param name="Min">the shortest one</param>
/// <param name="Max">the longest one</param>
/// <param name="Median">half of the times are shorter. null = only the range is known</param>
public readonly record struct SeenRange(int Min, int Max, int? Median)
{
    public static SeenRange? Of(IReadOnlyCollection<int> samples) => TimeRange.Of(samples) is { } range ? new SeenRange(range.Min, range.Max, CombatTimes.Median(samples)) : null;
    public static SeenRange Of(TimeRange range) => new(range.Min, range.Max, null);
}

/// <summary>Compares the pauses which were seen with a timer of a script. The server acts late when the creature is busy,
/// e.g. it casts another spell or is stunned, but never early.</summary>
public static class TimerComparison
{
    /// <summary>The time in the sniff is the one of the client.</summary>
    private const int EarlyMs = 500;
    /// <summary>It can be busy that long.</summary>
    public const int LateMs = 3000;
    /// <summary>One of so many can be a mistake.</summary>
    private const int EarlyOutliers = 10;

    /// <summary>Fewer can be a creature which was stunned.</summary>
    private const int EnoughLate = 3;

    /// <returns>what is wrong, null = the timer can be the one of the sniff</returns>
    public static string? Compare(IReadOnlyCollection<int> seen, TimeRange timer)
    {
        if (seen.Count == 0)
            return null;
        if (TooEarly(seen, timer) is { } early)
            return early;
        var late = seen.Count(s => s > timer.Max + LateMs);
        return late >= EnoughLate && late * 2 > seen.Count ? $"{late} of {seen.Count} came more than {LateMs.Seconds()} later, after up to {seen.Max().Seconds()}" : null;
    }

    /// <summary>A timer never comes before its shortest time, also when only a chance decides what it does.</summary>
    /// <returns>what is wrong, null = the timer can be the one of the sniff</returns>
    public static string? TooEarly(IReadOnlyCollection<int> seen, TimeRange timer) =>
        seen.Count(s => s < timer.Min - EarlyMs) is var early && early * EarlyOutliers > seen.Count && !IsPetty(early, seen.Min(), timer)
            ? $"{early} of {seen.Count} came more than {EarlyMs.Seconds()} earlier, after {seen.Min().Seconds()}" : null;

    private const int FewEarly = 3;
    /// <summary>In percent of the shortest time of the timer.</summary>
    private const int NearlyInTime = 60;

    /// <summary>One or two casts a bit too early: right, but nothing to change a script for.</summary>
    private static bool IsPetty(int early, int earliest, TimeRange timer) => early < FewEarly && Amounts.IsAtLeast(earliest, timer.Min, NearlyInTime);

    /// <summary>Less than this is no accident.</summary>
    private const double Unlikely = 0.01;
    /// <summary>The range of a timer which says nearly nothing about when it comes.</summary>
    private const int WideMs = 15000;

    /// <summary>The server takes a random time of the range: many times never come so close to each other in a much wider one.</summary>
    /// <param name="seen">the times</param>
    /// <param name="timer">of the script</param>
    /// <param name="longestMs">of a fight: later times can't be seen</param>
    /// <returns>what is wrong, null = the times can be random ones of the timer</returns>
    public static string? CompareWidth(IReadOnlyCollection<int> seen, TimeRange timer, long longestMs = long.MaxValue)
    {
        timer = timer with { Max = (int)Math.Clamp(longestMs, timer.Min, Math.Max(timer.Min, timer.Max)) };
        if (seen.Count < EnoughLate || timer.Max - timer.Min < WideMs || TimeRange.Of(seen) is not { } times)
            return null;
        var share = (times.Max - times.Min + EarlyMs) / (double)(timer.Max - timer.Min);
        // the chance that so many random numbers lie in a part of their range
        return share < 1 && seen.Count * Math.Pow(share, seen.Count - 1) - (seen.Count - 1) * Math.Pow(share, seen.Count) < Unlikely
            ? $"all {seen.Count} came after {times}, the range of the timer is much wider" : null;
    }

    /// <summary>Below this chance the range is worth a look.</summary>
    private const double Doubtful = 0.1;

    /// <summary>All times lie at the beginning of a wide range. That alone is no mistake: short fights never show the later ones.</summary>
    public static bool IsRatherShorter(IReadOnlyCollection<int> seen, TimeRange timer) =>
        seen.Count > 0 && timer.Max - timer.Min >= WideMs && Math.Pow(Math.Clamp((seen.Max() + EarlyMs - timer.Min) / (double)(timer.Max - timer.Min), 0, 1), seen.Count) < Doubtful;

    /// <summary>It never came when it had to, nor the time after that: one longer pause can be a creature which was stunned.</summary>
    public static bool IsAlwaysMissed(IReadOnlyCollection<int> pauses, int repeatMax) => pauses.Count > 0 && pauses.All(p => IsNeverRepeated(p, repeatMax));

    /// <summary>Fewer can be a creature which was busy each time.</summary>
    private const int ManyTimes = 10;

    /// <summary>Not one of many came in the range: the shortest one is a creature which was not busy.</summary>
    public static bool IsAlwaysLater(IReadOnlyCollection<int> pauses, TimeRange timer) =>
        pauses.Count >= ManyTimes && pauses.Min() > timer.Max + Math.Max(0, EarlyMs - (timer.Max - timer.Min));

    /// <summary>It happened too often for the chance.</summary>
    public static bool IsTooOften(int times, int occasions, int chancePct)
    {
        var chance = chancePct / 100.0;
        double none = Math.Pow(1 - chance, occasions), less = 0;
        // the chances for 0, 1, 2... times
        for (int i = 0; i < times; ++i)
        {
            less += none;
            none *= (occasions - i) / (i + 1.0) * chance / (1 - chance);
        }
        return 1 - less < Unlikely;
    }

    /// <summary>After a time without luck the timer has to run once more, so the pause is at least two times as long.</summary>
    /// <returns>null = it can be the chance of the script</returns>
    public static string? TooOftenAgain(IReadOnlyCollection<int> pauses, TimeRange timer, int chancePct)
    {
        if (chancePct is <= 0 or >= CombatSpell.Always || timer.Min <= 0)
            return null;
        var atFirst = pauses.Count(pause => IsEarly(pause, 2 * timer.Min));
        return IsTooOften(atFirst, pauses.Count, chancePct)
            ? $"{atFirst} of {pauses.Count} pauses are of one timer, so the next one came nearly each time: the script does it in {chancePct}%" : null;
    }

    /// <summary>One missed cast can be a creature which was stunned, two are another timer.</summary>
    public static bool IsNeverRepeated(long longestWithout, int repeatMax) => IsOver(longestWithout, 2 * repeatMax);

    /// <summary>The timer can't have elapsed so soon.</summary>
    public static bool IsEarly(int milliseconds, int timerMin) => milliseconds + EarlyMs < timerMin;

    /// <summary>The server can be late, but never early.</summary>
    public static bool IsPossible(int milliseconds, TimeRange timer) => !IsEarly(milliseconds, timer.Min) && !IsOver(milliseconds, timer.Max);

    /// <summary>How many times a timer can have elapsed in this time.</summary>
    public static int MostTimes(long milliseconds, int timerMin) => (int)((milliseconds + EarlyMs) / timerMin);

    /// <summary>How many times a timer had to elapse in this time.</summary>
    /// <param name="milliseconds">how long it was in sight</param>
    /// <param name="firstMax">until the first time</param>
    /// <param name="repeatMax">until each next one, 0 = only once</param>
    public static int CountOf(long milliseconds, int firstMax, int repeatMax) =>
        !IsOver(milliseconds, firstMax) ? 0 : repeatMax <= 0 ? 1 : 1 + (int)((milliseconds - firstMax - LateMs - 1) / (repeatMax + LateMs));

    /// <summary>The timer had to elapse in this time.</summary>
    public static bool IsOver(long milliseconds, int timerMax) => milliseconds > (long)timerMax + LateMs;
}
