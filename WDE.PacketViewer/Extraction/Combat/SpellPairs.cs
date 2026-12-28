using System.Collections.Generic;
using System.Linq;
using WDE.PacketViewer.Extraction.Verification;

namespace WDE.PacketViewer.Extraction.Combat;

/// <summary>A spell which always came soon after another one: timers of their own would drift apart.</summary>
/// <param name="Spell">the second one</param>
/// <param name="First">the one before it</param>
/// <param name="After">how long after it</param>
/// <param name="Count">so many times it was seen</param>
public readonly record struct SpellPair(uint Spell, uint First, TimeRange After, int Count);

internal static class SpellPairs
{
    private const int MinTimes = 2;
    private const int SoonMs = 3000;
    /// <summary>In milliseconds: two timers rarely differ by so little each time.</summary>
    private const int MaxSpread = 700;

    /// <param name="fights">of one entry</param>
    /// <param name="drafted">the spells to look at</param>
    public static IReadOnlyList<SpellPair> Find(IReadOnlyList<Fight> fights, IReadOnlyCollection<uint> drafted)
    {
        var pauses = new Dictionary<(uint Spell, uint First), List<int>>();
        var count = new Dictionary<uint, int>();
        foreach (var casts in fights.Select(f => f.Casts))
            for (int i = 0; i < casts.Count; ++i)
            {
                var spell = casts[i].Spell;
                // (several at once are one step)
                if (i > 0 && casts[i - 1].Spell == spell && casts[i].TimeMs - casts[i - 1].TimeMs <= FightRecorder.SameUpdateMs)
                    continue;
                count[spell] = count.GetValueOrDefault(spell) + 1;
                if (i == 0 || casts[i - 1].Spell == spell || casts[i].TimeMs - casts[i - 1].TimeMs is not (<= SoonMs and var pause))
                    continue;
                if (!pauses.TryGetValue((spell, casts[i - 1].Spell), out var known))
                    pauses[(spell, casts[i - 1].Spell)] = known = [];
                known.Add((int)pause);
            }
        // each of both comes only with the other one (the fight can end between them)
        return [.. pauses.Where(p => p.Value.Count >= MinTimes && p.Value.Count == count[p.Key.Spell] && count[p.Key.First] <= p.Value.Count + 1 &&
                                     p.Value.Max() - p.Value.Min() <= MaxSpread && drafted.Contains(p.Key.Spell) && drafted.Contains(p.Key.First))
            .Select(p => new SpellPair(p.Key.Spell, p.Key.First, new TimeRange(p.Value.Min(), p.Value.Max()), p.Value.Count))];
    }
}
