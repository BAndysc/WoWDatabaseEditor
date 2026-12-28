using System.Collections.Generic;
using System.Linq;
using WDE.Common.Services;
using WDE.PacketViewer.Extraction.Extractors;
using WDE.PacketViewer.Extraction.Verification;

namespace WDE.PacketViewer.Extraction.Combat;

public readonly record struct FightEmote(uint Emote, long TimeMs, int Packet);

/// <summary>Finds out what the emotes in the middle of fights answer: a spell of the creature, or the death of another one.</summary>
public static class FightEmotes
{
    private const int EnoughTimes = 3;
    /// <summary>In percent, of the times of the emote.</summary>
    private const int Mostly = 80;
    private const int AfterSpellMs = 1500, AfterDeathMs = 500;

    /// <summary>Notes for who writes the script.</summary>
    public static IEnumerable<string> Describe(IReadOnlyList<Fight> fights, IDbcSpellService spells)
    {
        foreach (var emotes in fights.SelectMany(fight => fight.Emotes.Select(emote => (fight, emote))).GroupBy(e => e.emote.Emote))
        {
            var times = emotes.Count();
            bool IsMostly(int count) => count >= EnoughTimes && Amounts.IsAtLeast(count, times, Mostly);

            var afterDeath = emotes.Where(e => IsAfter(e.fight.DeathsInSniff, e.emote.TimeMs)).ToList();
            if (IsMostly(afterDeath.Count))
            {
                yield return $"Plays the emote {emotes.Key} when somebody dies next to it, {afterDeath.Count} of {times} times (packet " +
                    $"{afterDeath[0].emote.Packet}): a kill event? It is not in the draft";
                continue;
            }
            var bySpell = emotes.SelectMany(e => e.fight.Casts.Where(c => e.emote.TimeMs - c.TimeMs is >= 0 and <= AfterSpellMs).DistinctBy(c => c.Spell)
                .Select(c => (c.Spell, e.emote.Packet, After: (int)(e.emote.TimeMs - c.TimeMs)))).GroupBy(c => c.Spell).MaxBy(g => g.Count());
            if (bySpell != null && IsMostly(bySpell.Count()))
                yield return $"Plays the emote {emotes.Key} {TimeRange.Of(bySpell.Select(c => c.After).ToList())} after {spells.Named(bySpell.Key)}, " +
                    $"{bySpell.Count()} of {times} times (packet {bySpell.First().Packet}). It is not in the draft";
        }
    }

    private static bool IsAfter(IReadOnlyList<long> deaths, long time)
    {
        int low = 0, high = deaths.Count;
        while (low < high)
        {
            var middle = (low + high) / 2;
            if (deaths[middle] <= time)
                low = middle + 1;
            else
                high = middle;
        }
        return low > 0 && time - deaths[low - 1] <= AfterDeathMs;
    }
}
