using System.Collections.Generic;
using NUnit.Framework;
using WDE.PacketViewer.Extraction.Extractors;
using WDE.PacketViewer.Mcp.SniffEvents;

namespace WDE.PacketViewer.Test.Extraction;

public class QuestOfOutcomeTests
{
    private const uint Quest = 12606;

    private static SniffEvent Deed(int packet, SniffEventType type, uint quest = Quest) => new() { Packet = packet, Type = type, Quest = quest };

    private static readonly List<SniffEvent> Events = [Deed(100, SniffEventType.QuestAccept), Deed(200, SniffEventType.QuestReward)];

    [TestCase(new[] { 110, 150 }, new[] { 50, 250 }, Quest)]
    [TestCase(new[] { 110, 150 }, new[] { 50, 120 }, null, Description = "the other one comes with the quest as well")]
    [TestCase(new[] { 110, 250 }, new[] { 50, 60 }, null, Description = "it comes without the quest, too")]
    [TestCase(new[] { 110 }, new[] { 50, 250 }, null, Description = "too few")]
    [TestCase(new[] { 50, 60 }, new[] { 110, 150 }, null)]
    public void OnlyWithTheQuest(int[] packets, int[] others, uint? expected) => Assert.That(QuestOfOutcome.Find(Events, packets, others), Is.EqualTo(expected));

    [Test]
    public void TwoQuestsAtOnceTellNothing()
    {
        List<SniffEvent> events = [Deed(90, SniffEventType.QuestAccept, 1), .. Events, Deed(210, SniffEventType.QuestReward, 1)];
        Assert.That(QuestOfOutcome.Find(events, [110, 150], [50, 250]), Is.Null);
    }
}
