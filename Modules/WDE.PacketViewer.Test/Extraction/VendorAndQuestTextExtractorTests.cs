using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using WDE.PacketViewer.Extraction.Extractors;
using WDE.QueryGenerators.Base;

namespace WDE.PacketViewer.Test.Extraction;

public class VendorAndQuestTextExtractorTests
{
    private static VendorItemRow Item(int item, uint type = 1, uint cost = 0) => new(item, type, cost, 0, 0, 0, false);

    [TestCase(new[] { 0, 0 }, new[] { 0, 0 }, Description = "nobody numbers them")]
    [TestCase(new[] { 1, 7 }, new[] { 8, 9 })]
    [TestCase(new int[0], new[] { 865, 866 })]
    public void NewItemsComeAfterTheOnesOfTheDatabase(int[] known, int[] expected) =>
        Assert.That(VendorExtractor.WithSlots([Item(1) with { Slot = 865 }, Item(2) with { Slot = 866 }], [.. known.Select((slot, i) => Item(10 + i) with { Slot = slot })]).Select(i => i.Slot), Is.EqualTo(expected));

    [TestCase(1u, 3u, 3600u, Description = "most vendors have three of them")]
    [TestCase(4u, 5u, 7200u, Description = "more was left than most have")]
    [TestCase(9u, 9u, 9000u, Description = "nobody has so many")]
    [TestCase(0u, 0u, 0u, Description = "it never runs out")]
    public void ALimitedItemGetsTheStockOfOtherVendors(uint left, uint most, uint restock)
    {
        VendorStock[] stocks = [new(1, 3, 3600, 6), new(1, 5, 7200, 2), new(2, 9, 1, 50)];
        var item = VendorExtractor.WithUsualStock(new VendorItemRow(1, 1, 0, 0, left, 0, false), stocks);
        Assert.That((item.MaxCount, item.RestockSeconds), Is.EqualTo((most, restock)));
    }

    [Test]
    public void OnlyItemsTheDatabaseDoesNotHaveOnce()
    {
        var known = new[] { Item(1), Item(2, cost: 5), Item(3) };
        // the type of old clients is 0; 3 is a currency here; 2 has another cost; 4 is seen twice
        var sniffed = new[] { Item(1, 0), Item(3, 2), Item(2, cost: 6), Item(4, 0), Item(4) };
        Assert.That(VendorExtractor.Missing(sniffed, known, true), Is.EqualTo(new[] { Item(3, 2), Item(2, cost: 6), Item(4) }));
        Assert.That(VendorExtractor.Missing(sniffed, known, false).Select(i => i.Item), Is.EqualTo(new[] { 3, 4 }));
    }

    [Test]
    public void OldRewardsForGoldAreLeftOut()
    {
        VendorItemRow[] tokens = [Item(1, cost: 5), Item(2, cost: 5), Item(3)], gold = [Item(1, cost: 5), Item(2), Item(3)];
        List<VendorItemRow> sniffed = [Item(1), Item(4), Item(5, cost: 7)];
        List<VendorItemRow> ofTokens = [.. sniffed], ofGold = [.. sniffed];
        Assert.That(VendorExtractor.RemoveRepriced(ofTokens, tokens), Is.EqualTo(2));
        Assert.That(ofTokens, Is.EqualTo(new[] { Item(5, cost: 7) }));
        Assert.That(VendorExtractor.RemoveRepriced(ofGold, gold), Is.EqualTo(1), "only the one with a price of its own");
        Assert.That(ofGold, Is.EqualTo(new[] { Item(4), Item(5, cost: 7) }));
        List<VendorItemRow> forOtherTokens = [Item(1, cost: 9)];
        Assert.That(VendorExtractor.RemoveRepriced(forOtherTokens, gold), Is.EqualTo(1), "it is sold already, only the price is another one");
    }

    [Test]
    public void QuestTextsWithVariablesAreTheSame()
    {
        var emotes = new[] { new QuestTextEmote(1, 0) };
        var sniffed = new QuestTextRow("Well done, Someone.\n\nTake it.", emotes);
        Assert.That(QuestTextExtractor.Difference(sniffed, new QuestTextRow("Well done, $n.\n\nTake it.", emotes)), Is.EqualTo(new QuestTextExtractor.Changes(null, null)));
        var (text, newEmotes) = QuestTextExtractor.Difference(sniffed, new QuestTextRow("", []));
        Assert.That(text, Is.EqualTo(sniffed.Text));
        Assert.That(newEmotes, Is.EqualTo(emotes));
        // nothing in the sniff takes nothing away
        Assert.That(QuestTextExtractor.Difference(new QuestTextRow("", []), new QuestTextRow("a", emotes)).Emotes, Is.Null);
    }
}
