using System.Collections.Generic;
using System.Linq;

namespace WDE.PacketViewer.Extraction.Combat;

/// <summary>Creatures of an entry which choose from the same emotes.</summary>
/// <param name="Emotes">the most frequent first</param>
/// <param name="Units">their guids</param>
internal readonly record struct EmoteSet(IReadOnlyList<uint> Emotes, IReadOnlySet<string> Units)
{
    /// <summary>With fewer emotes of a creature nobody knows which others it has.</summary>
    private const int EnoughEmotes = 12;
    /// <summary>In percent of the emotes of two creatures: with so many in common they do the same.</summary>
    private const int SameEmotes = 50;

    /// <param name="emotesOf">what each creature played, and how often</param>
    /// <returns>one = all are alike, the largest group first</returns>
    public static IReadOnlyList<EmoteSet> Find(IReadOnlyDictionary<string, Dictionary<uint, int>> emotesOf)
    {
        var groups = new List<List<string>>();
        foreach (var (unit, own) in emotesOf.Where(e => e.Value.Values.Sum() >= EnoughEmotes).OrderByDescending(e => e.Value.Count))
        {
            var alike = groups.Find(group => group.Exists(other => AreAlike(own.Keys, emotesOf[other].Keys)));
            if (alike != null)
                alike.Add(unit);
            else
                groups.Add([unit]);
        }
        return [.. groups.OrderByDescending(g => g.Count).Select(group => new EmoteSet(
            [.. group.SelectMany(unit => emotesOf[unit]).GroupBy(e => e.Key, e => e.Value).OrderByDescending(e => e.Sum()).Select(e => e.Key)], group.ToHashSet()))];
    }

    private static bool AreAlike(IReadOnlyCollection<uint> a, IReadOnlyCollection<uint> b) => Amounts.IsAtLeast(a.Intersect(b).Count(), a.Union(b).Count(), SameEmotes);
}
