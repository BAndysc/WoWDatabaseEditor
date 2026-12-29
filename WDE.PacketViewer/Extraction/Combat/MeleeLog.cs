using System.Collections.Generic;
using WDE.Common.Utils;

namespace WDE.PacketViewer.Extraction.Combat;

/// <summary>Who hits whom with a weapon: it tells the victim of a creature. The guids are the ones of the events.</summary>
public sealed class MeleeLog
{
    /// <summary>After a longer break it can have another victim. (while it casts it does not hit)</summary>
    private const int SameVictimMs = 10000;
    /// <summary>An enemy which did not hit for so long can be gone.</summary>
    private const int EnemyMs = 8000;

    /// <param name="TimeMs">since the beginning of the sniff</param>
    /// <param name="Other">the one who is hit, or who hits</param>
    /// <param name="IsAttack">the other one is hit</param>
    private readonly record struct Swing(long TimeMs, string Other, bool IsAttack);

    private readonly Dictionary<string, List<Swing>> swings = new();

    /// <summary>The server tells the new target of a unit in the update after what it did.</summary>
    private const int SameUpdateMs = 300;
    /// <summary>A unit looks at the target of its spell for a moment, also when that is not its victim.</summary>
    private const int LooksAtTargetMs = 2000;

    /// <param name="TimeMs">since the beginning of the sniff</param>
    /// <param name="Target">null = nobody</param>
    private readonly record struct TargetChange(long TimeMs, string? Target);

    private readonly Dictionary<string, List<TargetChange>> targets = new();

    /// <param name="unit">which has a new target</param>
    /// <param name="target">null = none</param>
    /// <param name="timeMs">since the beginning of the sniff</param>
    public void AddTarget(string unit, string? target, long timeMs) =>
        (targets.TryGetValue(unit, out var list) ? list : targets[unit] = []).Add(new TargetChange(timeMs, target));

    /// <summary>The unit begins to attack another one in this moment, and goes on with it.</summary>
    public bool TurnsTo(string unit, string target, long timeMs)
    {
        if (!targets.TryGetValue(unit, out var list))
            return false;
        var index = list.LastUntil(timeMs + SameUpdateMs, static change => change.TimeMs);
        return index >= 0 && list[index].Target == target && list[index].TimeMs >= timeMs - SameUpdateMs && (index == 0 || list[index - 1].Target != target) &&
               // (without a target it is dead or left the fight: that is no way back to its victim)
               (index + 1 == list.Count || list[index + 1].Target == null || list[index + 1].TimeMs - timeMs >= LooksAtTargetMs);
    }

    public void Add(string attacker, string victim, long timeMs)
    {
        ListOf(attacker).Add(new Swing(timeMs, victim, true));
        ListOf(victim).Add(new Swing(timeMs, attacker, false));
    }

    /// <returns>whom it hits before and after this time, null = not known, or it changed</returns>
    public string? VictimAt(string attacker, long timeMs)
    {
        if (!swings.TryGetValue(attacker, out var list))
            return null;
        var after = list.FirstFrom(timeMs, static swing => swing.TimeMs);
        var next = after;
        while (next < list.Count && !list[next].IsAttack)
            next++;
        var before = after - 1;
        while (before >= 0 && !list[before].IsAttack)
            before--;
        return before >= 0 && next < list.Count && timeMs - list[before].TimeMs <= SameVictimMs && list[next].TimeMs - timeMs <= SameVictimMs && list[before].Other == list[next].Other
            ? list[before].Other : null;
    }

    /// <summary>A usual pause between two blows, and as much for the bar of a cast between them.</summary>
    private const int InReachMs = 4000;

    /// <summary>It hits this one with its weapon right before and right after this time: the two are next to each other.</summary>
    public bool IsNextTo(string attacker, string victim, long timeMs) =>
        FirstVictimOf(attacker, timeMs, timeMs + InReachMs) == victim && LastVictimOf(attacker, timeMs - InReachMs, timeMs - 1) == victim;

    private string? LastVictimOf(string attacker, long fromMs, long untilMs)
    {
        if (swings.TryGetValue(attacker, out var list))
            for (int i = list.LastUntil(untilMs, static swing => swing.TimeMs); i >= 0 && list[i].TimeMs >= fromMs; --i)
                if (list[i].IsAttack)
                    return list[i].Other;
        return null;
    }

    /// <summary>More than one fights with it around this time.</summary>
    public bool HasSeveralEnemies(string unit, long timeMs)
    {
        if (!swings.TryGetValue(unit, out var list))
            return false;
        string? first = null;
        for (int i = list.FirstFrom(timeMs - EnemyMs, static swing => swing.TimeMs); i < list.Count && list[i].TimeMs <= timeMs + EnemyMs; ++i)
        {
            first ??= list[i].Other;
            if (list[i].Other != first)
                return true;
        }
        return false;
    }

    /// <summary>One of the two hit the other one. Who fights from far away never does.</summary>
    public bool HasFoughtWith(string unit, string one) => swings.TryGetValue(unit, out var list) && list.Exists(swing => swing.Other == one);

    /// <returns>whom it hits first in this time, null = nobody</returns>
    public string? FirstVictimOf(string attacker, long fromMs, long untilMs) => FirstIn(attacker, fromMs, untilMs, true);

    /// <returns>who hits it first in this time, null = nobody</returns>
    public string? FirstAttackerOf(string victim, long fromMs, long untilMs) => FirstIn(victim, fromMs, untilMs, false);

    private string? FirstIn(string unit, long fromMs, long untilMs, bool isAttack)
    {
        if (swings.TryGetValue(unit, out var list))
            for (int i = list.FirstFrom(fromMs, static swing => swing.TimeMs); i < list.Count && list[i].TimeMs <= untilMs; ++i)
                if (list[i].IsAttack == isAttack)
                    return list[i].Other;
        return null;
    }

    private List<Swing> ListOf(string unit) => swings.TryGetValue(unit, out var list) ? list : swings[unit] = [];
}
