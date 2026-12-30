using System.Collections.Generic;
using System.Linq;
using WDE.PacketViewer.Extraction.Drafts;
using WDE.QueryGenerators.Base;

namespace WDE.PacketViewer.Extraction.Combat;

/// <summary>What creatures take into their hands for an emote, e.g. a mug to drink.</summary>
/// <param name="Emote">the emote</param>
/// <param name="Items">what they hold then</param>
/// <param name="KeptMs">how long, in the middle.</param>
/// <param name="Times">it was seen so many times</param>
/// <param name="Of">so often the emote was played</param>
public readonly record struct HeldForEmote(uint Emote, EquipmentItems Items, int KeptMs, int Times, int Of)
{
    /// <summary>The ids of the items, e.g. "item 2202" or "nothing".</summary>
    public string DescribeItems() => string.Join(" and ", new[] { Items.MainHand, Items.OffHand, Items.Ranged }.Where(item => item != 0)) is { Length: > 0 } items ? $"item {items}" : "nothing";
}

/// <summary>Collects the changes of the equipment which come in the moment of an emote.</summary>
internal sealed class HeldForEmotes
{
    private const int MinTimes = 3;
    /// <summary>In percent of the emotes. The same emote can be there with and without the item: these are two gestures.</summary>
    private const int EnoughTimes = 20;

    private readonly record struct Change(EquipmentItems Items, int KeptMs);

    private readonly Dictionary<uint, List<Change>> changes = [];

    /// <param name="emote">which was played</param>
    /// <param name="items">what it holds since that moment</param>
    /// <param name="keptMs">until the next change</param>
    public void Add(uint emote, EquipmentItems items, int keptMs)
    {
        if (!changes.TryGetValue(emote, out var ofEmote))
            ofEmote = changes[emote] = [];
        ofEmote.Add(new Change(items, keptMs));
    }

    /// <param name="emotes">how often each was played</param>
    /// <returns>only what comes again and again with the emote</returns>
    public IEnumerable<HeldForEmote> Find(IReadOnlyDictionary<uint, int> emotes)
    {
        foreach (var (emote, seen) in changes)
        {
            var usual = seen.GroupBy(c => c.Items).MaxBy(g => g.Count())!;
            var (times, of) = (usual.Count(), emotes.GetValueOrDefault(emote));
            if (times < MinTimes || !Amounts.IsAtLeast(times, of, EnoughTimes))
                continue;
            yield return new HeldForEmote(emote, usual.Key, CombatTimes.Median(usual.Select(c => c.KeptMs)), times, of);
        }
    }
}
