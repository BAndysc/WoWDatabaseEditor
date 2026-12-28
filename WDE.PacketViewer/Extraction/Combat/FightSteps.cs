using System.Collections.Generic;
using System.Linq;
using WDE.PacketViewer.Extraction.Verification;

namespace WDE.PacketViewer.Extraction.Combat;

/// <summary>Finds the spells which come each time the same time after another one, while that one has no regular timer: one event with waits casts both.</summary>
internal static class FightSteps
{
    private const int MinTimes = 3;
    private const int LongestMs = 10_000;
    /// <summary>The waits of one script differ only by the updates of the server.</summary>
    private const int MaxSpreadMs = 300;
    /// <summary>What begins the steps comes at so different times that two timers can't stay together by accident.</summary>
    private const int MinPauseSpreadMs = 3000;

    /// <param name="fights">of one entry</param>
    /// <param name="cast">the spells to look at</param>
    public static IReadOnlyList<SpellStep> Find(IReadOnlyList<Fight> fights, IReadOnlyCollection<uint> cast)
    {
        var result = new List<SpellStep>();
        foreach (var spell in cast)
        {
            SpellStep? nearest = null;
            foreach (var first in cast)
                if (first != spell && WaitsAfter(fights, spell, first) is { } waits && TimeRange.Of(waits) is { } after && !(nearest?.After.Min <= after.Min))
                    nearest = new SpellStep(spell, first, after, waits.Count);
            if (nearest is { } step)
                result.Add(step);
        }
        return result;
    }

    /// <returns>null = it is not the next step of the other one</returns>
    private static List<int>? WaitsAfter(IReadOnlyList<Fight> fights, uint spell, uint first)
    {
        var (waits, startsOfFirst) = (new List<int>(), new List<int>());
        foreach (var fight in fights)
        {
            long? begun = null;
            foreach (var cast in fight.Casts)
                if (cast.Spell == first)
                {
                    startsOfFirst.Add((int)(cast.TimeMs - (begun ?? fight.StartMs ?? fight.SeenFromMs)));
                    begun = cast.TimeMs;
                }
                else if (cast.Spell == spell)
                {
                    if (begun is not { } since || cast.TimeMs - since is <= FightRecorder.SameUpdateMs or > LongestMs)
                        return null;
                    waits.Add((int)(cast.TimeMs - since));
                }
        }
        return waits.Count >= MinTimes && waits.Count == startsOfFirst.Count && waits.Max() - waits.Min() <= MaxSpreadMs
               && startsOfFirst.Max() - startsOfFirst.Min() >= MinPauseSpreadMs ? waits : null;
    }
}
