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

    [TestCase(80.6f, 2, true)]
    [TestCase(80.6f, 1, false)]
    [TestCase(45, 4, true)]
    [TestCase(19, 4, false)]
    public void WhatUsuallyDropsIsNotMissingByChance(float chance, int corpses, bool isGone) => Assert.That(LootExtractor.IsGone(chance, corpses), Is.EqualTo(isGone));

    [Test]
    public void CorpseInPartsAndOpenedAgainIsOneOpening()
    {
        var loot = SeenLoot.Count(new[]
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
        Assert.That((loot.Money.Min, loot.Money.Max), Is.EqualTo((30u, 50u)));
        Assert.That(loot.Packets, Is.EqualTo(new[] { 1, 4 }));
        var seven = loot.Items[new DroppedItem(7, false)];
        Assert.That((seven.Times, seven.MinCount, seven.MaxCount), Is.EqualTo((2, 2u, 6u)));
        Assert.That(loot.Items[new DroppedItem(8, false)].Times, Is.EqualTo(1));
    }

    [TestCase(1, 1, null, 100)]
    [TestCase(1, 1, 14f, 22)] // one corpse says little
    [TestCase(6, 10, 25f, 42)] // rounded
    [TestCase(1, 19, 0.02f, 1, Description = "a rare one, by chance")]
    [TestCase(1, 8, 1.5f, 3)]
    [TestCase(1, 3, 4.7f, 8)]
    [TestCase(3, 8, 0.8f, 37.5f, Description = "too often for that chance")]
    [TestCase(1, 40, 14f, 2.5f)] // enough of them
    public void TheUsualChanceHelpsFewCorpses(int times, int openings, float? usual, float chance) =>
        Assert.That(LootExtractor.Chance(times, openings, usual), Is.EqualTo(chance));

    [Test]
    public void ChestOpenedMuchLaterHasNewLoot()
    {
        var loots = new[] { Loot(1, 0, "chest", "100", 0, Item(7, 1, 1)), Loot(2, 5_000, "chest", "100", 0, Item(7, 1, 1)), Loot(3, 400_000, "chest", "200", 0, Item(9, 1, 1)) };

        var loot = SeenLoot.Count(new[] { loots }, true);
        Assert.That(loot.Openings, Is.EqualTo(2));
        Assert.That(loot.Items.Values.Select(i => i.Times), Is.EqualTo(new[] { 1, 1 }));
    }
}
