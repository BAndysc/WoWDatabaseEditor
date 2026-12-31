using System.Collections.Generic;
using System.Linq;

namespace WDE.PacketViewer.Extraction.Drafts;

/// <summary>The random emote actions choose each of their parameters equally often: a frequent emote needs several of them.</summary>
internal static class EmoteShares
{
    /// <summary>A smaller difference (in percent) between the seen and the drafted part is chance.</summary>
    private const int SamePercent = 10;

    /// <param name="emotes">the most frequent first</param>
    /// <param name="times">how often each was seen</param>
    /// <param name="slots">parameters of the action</param>
    /// <returns>what to write to the parameters: at most as many as there are</returns>
    public static List<uint> Spread(IReadOnlyList<uint> emotes, IReadOnlyDictionary<uint, int> times, int slots)
    {
        var drafted = emotes.Take(slots).ToList();
        var all = times.Values.Sum();
        // (its part of all emotes, without the part which each drafted one has)
        if (all == 0 || !Amounts.IsAtLeast(times.GetValueOrDefault(emotes[0]) * drafted.Count - all, all * drafted.Count, SamePercent))
            return drafted;
        return Fill(drafted, times, slots);
    }

    /// <summary>The same, but no place is left empty.</summary>
    /// <param name="drafted">not more than places</param>
    /// <param name="times">how often each was seen</param>
    /// <param name="slots">the places</param>
    public static List<uint> Fill(IReadOnlyList<uint> drafted, IReadOnlyDictionary<uint, int> times, int slots)
    {
        // each of them is there once, and the next one goes to the emote which has the fewest compared with how often it was seen (the method of Sainte-Laguë)
        var count = Enumerable.Repeat(1, drafted.Count).ToArray();
        for (var slot = drafted.Count; slot < slots; ++slot)
        {
            var next = 0;
            for (var i = 1; i < drafted.Count; ++i)
                if (times.GetValueOrDefault(drafted[i]) * (2 * count[next] + 1) > times.GetValueOrDefault(drafted[next]) * (2 * count[i] + 1))
                    next = i;
            ++count[next];
        }
        return [.. drafted.SelectMany((emote, i) => Enumerable.Repeat(emote, count[i]))];
    }
}
