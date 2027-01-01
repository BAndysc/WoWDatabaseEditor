using System;
using System.Collections.Generic;
using System.Linq;

namespace WDE.PacketViewer.Extraction.Combat;

/// <param name="AfterMs">from the beginning of the fight, null = it was fighting already when the player came</param>
/// <param name="HealthPct">of the one who speaks, null = the sniff does not tell</param>
public readonly record struct LineMoment(int? AfterMs, float? HealthPct)
{
    /// <summary>It lost no health in the fight: some creatures never have all of it.</summary>
    public bool IsUnhurt { get; init; }
    /// <summary>The entry of the creature to which it is said, 0 = a player, or nobody.</summary>
    public uint Listener { get; init; }
    /// <summary>Who comes into the world right after it, null = nobody.</summary>
    public CalledCreatures? Called { get; init; }

    public override string ToString() => (AfterMs, HealthPct) switch
    {
        ({ } after, { } health) => $"after {after.Seconds()} at {health:0}% health",
        ({ } after, null) => $"after {after.Seconds()}",
        (null, { } health) => $"at {health:0}% health",
        _ => "once"
    };
}

/// <summary>A line in the middle of fights which comes with no spell.</summary>
public sealed record UnexplainedLine(string Text, IReadOnlyList<LineMoment> Moments)
{
    private const int ShownMoments = 3;
    /// <summary>Fewer times can be an accident.</summary>
    private const int EnoughMoments = 2;
    private const int SameHealthPct = 6;
    /// <summary>With more health a creature has just begun to fight, so that tells nothing.</summary>
    private const int HealthyPct = 90;
    private const int SameTimeMs = 2000;

    public override string ToString() => $"'{Text}' ({string.Join(", ", Moments.Take(ShownMoments))}{(Moments.Count > ShownMoments ? ", ..." : "")}{Guess()})";

    private string Guess() => WhoComes() + Cause();

    /// <summary>Who comes each time after the line.</summary>
    private string WhoComes()
    {
        if (Moments[0].Called is not { } first || !Moments.All(m => m.Called?.Entry == first.Entry))
            return "";
        var (least, most) = (Moments.Min(m => m.Called!.Value.Count), Moments.Max(m => m.Called!.Value.Count));
        return $": {(least == most ? $"{most}" : $"{least} - {most}")}x creature {first.Entry} appears right after it, so the same event summons them";
    }

    private string Cause()
    {
        if (Moments.All(m => m.Listener != 0))
            return $": said to creature {string.Join(", ", Moments.Select(m => m.Listener).Distinct())}, rather an answer to what that one does";
        if (Moments.Count < EnoughMoments)
            return "";
        if (Moments.All(m => m is { HealthPct: <= HealthyPct, IsUnhurt: false }) && Moments.Max(m => m.HealthPct) - Moments.Min(m => m.HealthPct) <= SameHealthPct)
            return $": rather its health, below {MathF.Ceiling(Moments.Max(m => m.HealthPct)!.Value)}%";
        return Moments.All(m => m.AfterMs != null) && Moments.Max(m => m.AfterMs) - Moments.Min(m => m.AfterMs) <= SameTimeMs ? ": rather a timer" : "";
    }
}
