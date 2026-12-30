using System.Linq;
using NUnit.Framework;
using WDE.PacketViewer.Mcp.SniffEvents;

namespace WDE.PacketViewer.Test.Extraction;

public class QuestSummaryTests
{
    [Test]
    public void SpellsCastAlsoOutsideOfTheQuestAreRoutine()
    {
        SniffEvent Event(int packet, uint spell, string guid = "p", SniffEventType type = SniffEventType.SpellCast) => new() { Packet = packet, Type = type, Guid = guid, Spell = spell };
        var events = new[]
            {
                Event(12, 4, type: SniffEventType.PlayerUseItem), Event(12, 1), Event(13, 2), Event(1, 2), Event(30, 3, "other"), Event(31, 3, "other"), Event(32, 3, "other")
            }
            .Concat(Enumerable.Range(20, 3).SelectMany(p => new[] { Event(p, 1), Event(p, 4) }));
        // 2 is cast once outside, 3 by another one, 4 is the spell of an item
        Assert.That(SniffQuestSummaryTool.RoutineCasts(events, "p", 10, 15), Is.EquivalentTo(new[] { 1u }));
    }

    [TestCase(SniffEventType.Spawn, 4000, 4, Description = "the reward makes somebody appear")]
    [TestCase(SniffEventType.Spawn, 9000, 3, Description = "too late")]
    [TestCase(SniffEventType.QuestAccept, 4000, 3, Description = "the next quest")]
    public void TheAnswerToTheRewardBelongsToTheQuest(SniffEventType next, int timeMs, int lastPacket)
    {
        SniffEvent[] events =
        [
            new() { Packet = 1, TimeMs = 0, Type = SniffEventType.QuestAccept, Quest = 5 }, new() { Packet = 2, TimeMs = 1000, Type = SniffEventType.QuestReward, Quest = 5 },
            new() { Packet = 3, TimeMs = 2000, Type = SniffEventType.Chat }, new() { Packet = 4, TimeMs = timeMs, Type = next, Quest = 6 }
        ];
        Assert.That(QuestRange.Find(new SniffQuestSummaryInput { DocumentIndex = 0, Quest = 5 }, events).To, Is.EqualTo(lastPacket));
    }

    [Test]
    public void AQuestWithoutAcceptOrRewardHasARangeToo()
    {
        SniffEvent[] events =
        [
            new() { Packet = 1, TimeMs = 0, Type = SniffEventType.Chat }, new() { Packet = 2, TimeMs = 1000, Type = SniffEventType.QuestDetails, Quest = 5 },
            new() { Packet = 3, TimeMs = 2000, Type = SniffEventType.QuestKillCredit, Quest = 5 }, new() { Packet = 4, TimeMs = 30_000, Type = SniffEventType.Chat },
            new() { Packet = 5, TimeMs = 3_000_000, Type = SniffEventType.Chat }
        ];
        var range = QuestRange.Find(new SniffQuestSummaryInput { DocumentIndex = 0, Quest = 5 }, events);
        Assert.That((range.From, range.To), Is.EqualTo((2, 4)));
        Assert.That(range.Note, Does.Contain("not rewarded"));
    }
}
