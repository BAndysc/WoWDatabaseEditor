using System.Collections.Generic;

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
        var after = FirstFrom(list, timeMs);
        var next = after;
        while (next < list.Count && !list[next].IsAttack)
            next++;
        var before = after - 1;
        while (before >= 0 && !list[before].IsAttack)
            before--;
        return before >= 0 && next < list.Count && timeMs - list[before].TimeMs <= SameVictimMs && list[next].TimeMs - timeMs <= SameVictimMs && list[before].Other == list[next].Other
            ? list[before].Other : null;
    }

    /// <summary>More than one fights with it around this time.</summary>
    public bool HasSeveralEnemies(string unit, long timeMs)
    {
        if (!swings.TryGetValue(unit, out var list))
            return false;
        string? first = null;
        for (int i = FirstFrom(list, timeMs - EnemyMs); i < list.Count && list[i].TimeMs <= timeMs + EnemyMs; ++i)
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
            for (int i = FirstFrom(list, fromMs); i < list.Count && list[i].TimeMs <= untilMs; ++i)
                if (list[i].IsAttack == isAttack)
                    return list[i].Other;
        return null;
    }

    private List<Swing> ListOf(string unit) => swings.TryGetValue(unit, out var list) ? list : swings[unit] = [];

    /// <returns>the index of the first swing at this time or later</returns>
    private static int FirstFrom(List<Swing> list, long timeMs)
    {
        int low = 0, high = list.Count;
        while (low < high)
        {
            var middle = (low + high) / 2;
            if (list[middle].TimeMs < timeMs)
                low = middle + 1;
            else
                high = middle;
        }
        return low;
    }
}
