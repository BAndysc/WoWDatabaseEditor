using System;
using System.Collections.Generic;
using WDE.PacketViewer.Extraction.Verification;

namespace WDE.PacketViewer.Extraction.Drafts;

/// <summary>When a creature says something again and again in its fights, in milliseconds.</summary>
/// <param name="First">from the beginning of each fight</param>
/// <param name="Pauses">between the lines</param>
public sealed record LineTimer(IReadOnlyList<int> First, IReadOnlyList<int> Pauses);

/// <summary>What a creature says when it spawns (Spawn), when a fight begins (Aggro), or when it dies (Death). LowHealth = it runs for help, Timed = again and again.
/// The line has the other texts it says instead, no text = none.</summary>
public sealed record CombatLine(CombatCast When, int Chance, int HealthPct, SceneStep Line)
{
    /// <summary>Only when it is timed.</summary>
    public LineTimer? Timer { get; init; }
    /// <summary>How long after its moment it comes, in milliseconds. null = at once</summary>
    public TimeRange? After { get; init; }
    /// <summary>How many times it could say the line, 0 = not counted.</summary>
    public int Occasions { get; init; }
    /// <summary>How many times it said one of the lines then.</summary>
    public int Times { get; init; }
    /// <summary>Lines of creatures which were killed at once: they can be of the aggro or of the death.</summary>
    public int UnclearTimes { get; init; }

    /// <summary>The chance of a script fits what was seen.</summary>
    /// <param name="chance">in percent</param>
    /// <param name="tolerance">in percent</param>
    public bool CanHaveChance(int chance, int tolerance) => Occasions == 0 || UnclearTimes == 0 ? Math.Abs(chance - Chance) <= tolerance
        : chance >= PercentOf(Times - UnclearTimes) - tolerance && chance <= PercentOf(Times + UnclearTimes) + tolerance;

    private float PercentOf(int times) => Math.Clamp(times, 0, Occasions) * 100f / Occasions;

    /// <summary>The moment of a line.</summary>
    public static string NameOf(CombatCast when) => when switch
    {
        CombatCast.Aggro => "at the beginning of a fight", CombatCast.Death => "when it dies", CombatCast.Spawn => "when it spawns", CombatCast.Timed => "again and again in fights", _ => ""
    };
}

/// <param name="When">the moment</param>
/// <param name="Text">the line which was said then</param>
public readonly record struct SaidLine(CombatCast When, string Text);
