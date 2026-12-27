using System.Linq;
using NUnit.Framework;
using WDE.PacketViewer.Extraction.Extractors;
using WDE.QueryGenerators.Base;

namespace WDE.PacketViewer.Test.Extraction;

public class VendorAndQuestTextExtractorTests
{
    private static VendorItemRow Item(int item, uint type = 1, uint cost = 0) => new(item, type, cost, 0, 0, 0, false);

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
    public void QuestTextsWithVariablesAreTheSame()
    {
        var emotes = new[] { (1, 0u) };
        var sniffed = new QuestTextRow("Well done, Someone.\n\nTake it.", emotes);
        Assert.That(QuestTextExtractor.Difference(sniffed, new QuestTextRow("Well done, $n.\n\nTake it.", emotes)), Is.EqualTo(((string?)null, (object?)null)));
        var (text, newEmotes) = QuestTextExtractor.Difference(sniffed, new QuestTextRow("", System.Array.Empty<(int, uint)>()));
        Assert.That(text, Is.EqualTo(sniffed.Text));
        Assert.That(newEmotes, Is.EqualTo(emotes));
        // nothing in the sniff takes nothing away
        Assert.That(QuestTextExtractor.Difference(new QuestTextRow("", System.Array.Empty<(int, uint)>()), new QuestTextRow("a", emotes)).emotes, Is.Null);
    }
}
