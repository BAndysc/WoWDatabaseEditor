using System.Linq;
using NUnit.Framework;
using WDE.PacketViewer.Extraction.Extractors;
using WDE.PacketViewer.Mcp.SniffEvents;

namespace WDE.PacketViewer.Test.Extraction;

public class LootExtractorTests
{
    private static SniffedLoot Loot(int packet, long time, string owner, string part, uint coins, params SniffedLootItem[] items) =>
        new(packet, time, 5, false, owner, part, SniffedLoot.ReasonCorpse, coins, items);

    private static SniffedLootItem Item(int item, uint count, uint place) => new(item, false, count, place);

    [Test]
    public void CorpseInPartsAndOpenedAgainIsOneOpening()
    {
        var loot = LootExtractor.Count(new[]
        {
            new[]
            {
                Loot(1, 0, "corpse1", "100", 30),
                Loot(2, 0, "corpse1", "101", 0, Item(7, 2, 1), Item(8, 1, 2)),
                Loot(3, 500_000, "corpse1", "101", 0, Item(7, 2, 1)), // the same corpse, 7 was left there
                Loot(4, 500_000, "corpse2", "102", 50, Item(7, 5, 1), Item(7, 1, 2)) // two stacks
            }
        }, false);

        Assert.That(loot.Openings, Is.EqualTo(2));
        Assert.That((loot.MinCoins, loot.MaxCoins), Is.EqualTo((30u, 50u)));
        Assert.That(loot.Packets, Is.EqualTo(new[] { 1, 4 }));
        var seven = loot.Items[new LootExtractor.DroppedItem(7, false)];
        Assert.That((seven.Times, seven.MinCount, seven.MaxCount), Is.EqualTo((2, 2u, 6u)));
        Assert.That(loot.Items[new LootExtractor.DroppedItem(8, false)].Times, Is.EqualTo(1));
    }

    [Test]
    public void ChestOpenedMuchLaterHasNewLoot()
    {
        var loots = new[] { Loot(1, 0, "chest", "100", 0, Item(7, 1, 1)), Loot(2, 5_000, "chest", "100", 0, Item(7, 1, 1)), Loot(3, 400_000, "chest", "200", 0, Item(9, 1, 1)) };

        var loot = LootExtractor.Count(new[] { loots }, true);
        Assert.That(loot.Openings, Is.EqualTo(2));
        Assert.That(loot.Items.Values.Select(i => i.Times), Is.EqualTo(new[] { 1, 1 }));
    }
}
