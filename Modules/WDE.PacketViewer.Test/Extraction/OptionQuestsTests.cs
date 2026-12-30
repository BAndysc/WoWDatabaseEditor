using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using WDE.PacketViewer.Extraction;
using WDE.PacketViewer.Mcp.SniffEvents;

namespace WDE.PacketViewer.Test.Extraction;

public class OptionQuestsTests
{
    private const uint Talker = 29732, Stranger = 5, Quest = 12869, OtherQuest = 1, Menu = 9891, Option = 1;

    private static GossipWindow Window(int packet, bool hasOption) =>
        new(packet, Talker, true, Menu, 0, hasOption ? [new GossipWindowOption(0, 0, "Hello"), new GossipWindowOption(Option, 0, "An eagle, please")] : [new GossipWindowOption(0, 0, "Hello")]);

    private static SniffEvent Of(int packet, SniffEventType type, uint quest = Quest, uint entry = Talker) => new() { Packet = packet, TimeMs = packet, Type = type, Quest = quest, Entry = entry };

    private static IReadOnlyList<OptionQuest> Find(GossipWindow[] windows, params SniffEvent[] events) => OptionQuests.Find(windows, events, Menu, Option);

    [Test]
    public void AnOptionCanNeedATakenQuest()
    {
        var found = Find([Window(10, false), Window(40, true), Window(60, false)], Of(20, SniffEventType.QuestAccept), Of(30, SniffEventType.QuestObjectivesComplete), Of(50, SniffEventType.QuestReward),
            Of(25, SniffEventType.QuestAccept, OtherQuest, Stranger), Of(55, SniffEventType.QuestReward, OtherQuest, Stranger));
        Assert.That(found.Select(f => f.Quest), Is.EqualTo(new[] { Quest }), "the quest of the talker explains it better");
        Assert.That(found[0].Stages, Is.EqualTo(new[] { QuestStage.Done }));
        Assert.That(found[0].Describe("An eagle, please", "Pushed Too Far"), Does.Contain("Pushed Too Far").And.Contains("packet 40"));
    }

    [Test]
    public void TheSameStageWithAndWithoutTheOptionIsNoReason() =>
        Assert.That(Find([Window(10, false), Window(40, true), Window(45, false)], Of(20, SniffEventType.QuestAccept)), Is.Empty);

    [Test]
    public void WhatIsAlwaysThereNeedsNothing() => Assert.That(Find([Window(10, true), Window(40, true)], Of(20, SniffEventType.QuestAccept)), Is.Empty);

    [Test]
    public void AfterTheReward() => Assert.That(Find([Window(10, false), Window(40, true)], Of(20, SniffEventType.QuestReward))[0].Stages, Is.EqualTo(new[] { QuestStage.Rewarded }));
}
