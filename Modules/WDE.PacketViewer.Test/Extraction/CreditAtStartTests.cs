using NUnit.Framework;
using WDE.PacketViewer.Extraction.Extractors;
using WDE.PacketViewer.Mcp.SniffEvents;

namespace WDE.PacketViewer.Test.Extraction;

public class CreditAtStartTests
{
    private const uint Quest = 24951, Zeke = 38742;

    [TestCase(10_000, true)]
    [TestCase(10_300, true, Description = "a moment after the first line")]
    [TestCase(8_000, false, Description = "long before it")]
    public void ACreditInTheMomentOfTheFirstLineStartsTheScene(long creditMs, bool isFound)
    {
        SniffEvent[] events = [new() { Type = SniffEventType.Chat, TimeMs = 0 }, new() { Type = SniffEventType.QuestKillCredit, Quest = Quest, Id = Zeke, TimeMs = creditMs, Packet = 7 }, new() { Type = SniffEventType.Chat, TimeMs = 20_000 }];
        Assert.That(CreditAtStart.Find(events, 10_000), Is.EqualTo(isFound ? new CreditAtStart(Quest, Zeke, 7) : null));
    }

    [Test]
    public void TheClosestOneIsTaken()
    {
        SniffEvent[] events =
        [
            new() { Type = SniffEventType.QuestKillCredit, Quest = 1, Id = 2, TimeMs = 9_600 }, new() { Type = SniffEventType.QuestObjectivesComplete, Quest = Quest, TimeMs = 9_990, Packet = 8 }
        ];
        Assert.That(CreditAtStart.Find(events, 10_000), Is.EqualTo(new CreditAtStart(Quest, null, 8)));
    }
}
