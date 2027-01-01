using System;
using System.Collections.Generic;
using System.Linq;

namespace WDE.PacketViewer.Extraction.Verification;

/// <summary>Whether a step of a script comes when the sniff has it.</summary>
public enum StepTiming
{
    InTime,
    /// <summary>Its pause is too long or too short.</summary>
    Wrong,
    /// <summary>It is late because the creature stood on its way, the pause can be right.</summary>
    HeldUp
}

/// <summary>A row of a list which something was seen of.</summary>
/// <param name="Row">from 0</param>
/// <param name="At">when the script does it, from its start</param>
/// <param name="SeenMs">when it was seen, from the start of the scene</param>
public readonly record struct SeenRow(int Row, TimeRange At, long SeenMs)
{
    public int Width => At.Max - At.Min;
    /// <summary>From 0, when the row has several.</summary>
    public int Action { get; init; }
}

/// <summary>Another wait for a row of a list.</summary>
/// <param name="Row">from 0</param>
/// <param name="Before">what it waits now</param>
/// <param name="After">what it has to wait</param>
public readonly record struct CorrectedWait(int Row, TimeRange Before, TimeRange After)
{
    /// <summary>Only the later actions of the row wait: they have to be a row of their own.</summary>
    public bool IsSplit { get; init; }
}

/// <summary>A list whose waits were compared with the sniff.</summary>
/// <param name="Script">the name of the list, as the checks tell it</param>
/// <param name="Rows">in the order of the list, a row with several actions can be there several times</param>
/// <param name="StartsAt">when the script starts, from the start of the scene. null = only its first row tells it</param>
public sealed record SeenList(string Script, IReadOnlyList<SeenRow> Rows, long? StartsAt);

/// <summary>Finds the waits with which the rows of a list come when they were seen. Every row waits from the row before it, so a wrong wait makes all the later ones late.</summary>
public static class ListWaits
{
    /// <returns>the lists with a wrong wait</returns>
    public static IEnumerable<SeenList> Wrong(SceneVerification verification)
    {
        foreach (var steps in verification.Steps.Where(s => ScriptedScene.IsList(s.Place.Script)).GroupBy(s => s.Place.Script))
            if (steps.Any(s => s.Timing == StepTiming.Wrong))
                yield return new SeenList(steps.Key, [.. steps.Where(s => s is { SeenAt: not null, Timing: not StepTiming.HeldUp }).OrderBy(s => s.Place.Row).ThenBy(s => s.Place.Action ?? 0)
                    .DistinctBy(s => s.Place).Select(s => new SeenRow(s.Place.Row, s.At, s.SeenAt!.Value) { Action = s.Place.Action ?? 0 })], verification.Trigger is { Result: VerificationResult.Confirmed } ? verification.StartsAt : null);
    }

    /// <param name="waits">of all rows of the list</param>
    /// <param name="list">what was seen</param>
    /// <returns>only the rows which have to change</returns>
    public static IReadOnlyList<CorrectedWait> Correct(IReadOnlyList<TimeRange> waits, SeenList list)
    {
        if (list.Rows.Count == 0 || list.Rows[^1].Row >= waits.Count)
            return [];
        var corrected = waits.ToArray();
        // when the script starts, as far as its rows tell it
        var start = list.StartsAt ?? list.Rows[0].SeenMs - list.Rows[0].At.Middle;
        var (last, lastWidth) = (-1, 0);
        foreach (var row in list.Rows.DistinctBy(r => r.Row))
        {
            var late = row.SeenMs - start - row.At.Middle;
            var slack = Math.Max(0, row.Width - lastWidth) / 2;
            var isWrong = Math.Abs(late) > SceneVerifier.TimeTolerance + slack;
            if (isWrong && !Shift(corrected, last + 1, row.Row, (int)late))
                continue;
            // a random wait, or a new one, moves everything after it
            if (isWrong || slack > 0)
                start += late;
            (last, lastWidth) = (row.Row, row.Width);
        }
        return [.. Enumerable.Range(0, waits.Count).Where(i => corrected[i] != waits[i]).Select(i => new CorrectedWait(i, waits[i], corrected[i]))];
    }

    /// <summary>The row waits longer, or shorter. When its own wait is not long enough for that, the rows before it do, back to the first one.</summary>
    /// <returns>false = it can't come so early: it is in another order in the sniff</returns>
    private static bool Shift(TimeRange[] waits, int first, int row, int late)
    {
        if (late < 0 && waits[first..(row + 1)].Sum(w => w.Middle) + SceneVerifier.TimeTolerance < -late)
            return false;
        for (int i = row; i >= first && late != 0; --i)
        {
            var wait = Math.Max(0, waits[i].Middle + late);
            late += waits[i].Middle - wait;
            waits[i] = Around(waits[i], (int)TimeRounding.Nearest(wait));
        }
        return true;
    }

    /// <summary>A random wait stays one, only wide enough for what was seen.</summary>
    private static TimeRange Around(TimeRange before, int wait) => before.Min == before.Max ? new TimeRange(wait, wait) : new TimeRange(Math.Min(before.Min, wait), Math.Max(before.Max, wait));
}
