using System;
using System.Collections.Generic;
using System.Linq;
using WDE.Common.Utils;

namespace WDE.PacketViewer.Extraction.Combat;

/// <summary>Finds the spells which come each time right after somebody died: the kill makes the creature cast them, or the look for its next enemy, and no timer.</summary>
internal static class SpellsAfterDeaths
{
    private const int MinTimes = 4;
    private const int AfterMs = 1000;
    /// <summary>In percent of the time of the fights. When somebody dies all the time, every spell comes right after a death.</summary>
    private const int MostTimeAfterDeaths = 25;

    /// <param name="fights">of one entry</param>
    /// <param name="cast">the spells to look at</param>
    public static List<uint> Find(IReadOnlyList<Fight> fights, IReadOnlyCollection<uint> cast)
    {
        long all = 0, afterDeaths = 0;
        foreach (var fight in fights)
        {
            all += fight.EndMs - fight.SeenFromMs;
            afterDeaths += TimeAfterDeaths(fight);
        }
        return all == 0 || Amounts.IsAtLeast(afterDeaths, all, MostTimeAfterDeaths) ? [] : [.. cast.Where(spell => IsAfterDeaths(fights, spell))];
    }

    private static bool IsAfterDeaths(IReadOnlyList<Fight> fights, uint spell)
    {
        var times = 0;
        foreach (var fight in fights)
            foreach (var cast in fight.Casts)
                if (cast.Spell != spell)
                    continue;
                else if (fight.DeathsInSniff.LastUntil(cast.TimeMs, static death => death) is >= 0 and var last && cast.TimeMs - fight.DeathsInSniff[last] <= AfterMs)
                    times++;
                else
                    return false;
        return times >= MinTimes;
    }

    private static long TimeAfterDeaths(Fight fight)
    {
        long time = 0, countedTo = fight.SeenFromMs;
        foreach (var death in fight.DeathsInSniff)
        {
            var (from, to) = (Math.Max(death, countedTo), Math.Min(death + AfterMs, fight.EndMs));
            if (to <= from)
                continue;
            time += to - from;
            countedTo = to;
        }
        return time;
    }
}
