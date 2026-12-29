using System;
using System.Collections.Generic;
using System.Linq;
using WDE.PacketViewer.Mcp.SniffEvents;

namespace WDE.PacketViewer.Extraction.Extractors;

/// <param name="Id">of the item or the currency</param>
/// <param name="IsCurrency">they have numbers of their own</param>
public readonly record struct DroppedItem(int Id, bool IsCurrency);

public sealed class SeenItem
{
    public int Times { get; set; }
    public uint MinCount { get; set; } = uint.MaxValue;
    public uint MaxCount { get; set; }
}

public sealed class SeenLoot
{
    /// <summary>How many corpses or chests were opened.</summary>
    public int Openings { get; set; }
    public Dictionary<DroppedItem, SeenItem> Items { get; } = new();
    public SeenMoney Money { get; set; }
    public List<int> Packets { get; } = new();

    /// <summary>A chest which is opened again after this time has new loot.</summary>
    private const long SameOpeningMs = 60_000;

    /// <summary>One corpse is told in several packets (a part for the money, a part per player, once more when it is
    /// opened again): all of them are one opening. A chest comes back with the same guid.</summary>
    public static SeenLoot Count(IEnumerable<IReadOnlyList<SniffedLoot>> sniffs, bool isGameObject)
    {
        var result = new SeenLoot();
        var money = new SeenMoney();
        var openings = new List<List<SniffedLoot>>();
        foreach (var loots in sniffs)
            foreach (var ofOwner in loots.GroupBy(l => l.Owner))
            {
                List<SniffedLoot>? opening = null;
                foreach (var loot in ofOwner)
                {
                    if (opening == null || isGameObject && loot.TimeMs - opening[^1].TimeMs > SameOpeningMs)
                        openings.Add(opening = new List<SniffedLoot>());
                    opening.Add(loot);
                }
            }

        foreach (var opening in openings)
        {
            // items of an opened again corpse are the same places of the same list
            var items = opening.SelectMany(l => l.Items.Select(i => (Place: (l.LootObject, i.ListId, i.Item, i.IsCurrency), i.Quantity)))
                .GroupBy(i => i.Place).Select(g => (g.Key.Item, g.Key.IsCurrency, Quantity: g.Max(i => i.Quantity)));
            foreach (var item in items.GroupBy(i => new DroppedItem(i.Item, i.IsCurrency)))
            {
                if (!result.Items.TryGetValue(item.Key, out var seen))
                    seen = result.Items[item.Key] = new SeenItem();
                // stacks of one item are one drop
                var count = (uint)item.Sum(i => i.Quantity);
                seen.Times++;
                seen.MinCount = Math.Min(seen.MinCount, count);
                seen.MaxCount = Math.Max(seen.MaxCount, count);
            }
            money.Add(opening.Max(l => l.Coins));
            result.Packets.Add((opening.Find(l => l.Items.Count > 0 || l.Coins > 0) ?? opening[0]).Packet);
        }
        result.Openings = openings.Count;
        result.Money = money;
        return result;
    }
}
