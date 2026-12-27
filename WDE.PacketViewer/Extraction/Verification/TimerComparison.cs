using System;
using System.Collections.Generic;
using System.Linq;

namespace WDE.PacketViewer.Extraction.Verification;

/// <summary>Milliseconds.</summary>
public readonly record struct TimeRange(int Min, int Max)
{
    public static TimeRange? Of(IReadOnlyCollection<int> samples) => samples.Count == 0 ? null : new TimeRange(samples.Min(), samples.Max());

    public TimeRange Later(TimeRange by) => new(Min + by.Min, Max + Math.Max(by.Min, by.Max));
    public TimeRange Later(int milliseconds) => Later(new TimeRange(milliseconds, milliseconds));

    public override string ToString() => Min == Max ? $"{Min / 1000f:0.#} s" : $"{Min / 1000f:0.#} - {Max / 1000f:0.#} s";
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
        var early = seen.Count(s => s < timer.Min - EarlyMs);
        if (early * EarlyOutliers > seen.Count)
            return $"{early} of {seen.Count} came earlier, after {seen.Min() / 1000f:0.#} s";
        var late = seen.Count(s => s > timer.Max + LateMs);
        return late >= EnoughLate && late * 2 > seen.Count ? $"{late} of {seen.Count} came later, after up to {seen.Max() / 1000f:0.#} s" : null;
    }

    /// <summary>One missed cast can be a creature which was stunned, two are another timer.</summary>
    public static bool IsNeverRepeated(long longestWithout, int repeatMax) => IsOver(longestWithout, 2 * repeatMax);

    /// <summary>How many times a timer had to elapse in this time.</summary>
    /// <param name="milliseconds">how long it was in sight</param>
    /// <param name="firstMax">until the first time</param>
    /// <param name="repeatMax">until each next one, 0 = only once</param>
    public static int CountOf(long milliseconds, int firstMax, int repeatMax) =>
        !IsOver(milliseconds, firstMax) ? 0 : repeatMax <= 0 ? 1 : 1 + (int)((milliseconds - firstMax - LateMs - 1) / (repeatMax + LateMs));

    /// <summary>The timer had to elapse in this time.</summary>
    public static bool IsOver(long milliseconds, int timerMax) => milliseconds > (long)timerMax + LateMs;
}
