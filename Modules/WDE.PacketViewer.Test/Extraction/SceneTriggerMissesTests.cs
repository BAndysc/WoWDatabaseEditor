using System.Collections.Generic;
using NUnit.Framework;
using WDE.PacketViewer.Extraction.Drafts;
using WDE.PacketViewer.Extraction.Extractors;
using WDE.PacketViewer.Mcp.SniffEvents;

namespace WDE.PacketViewer.Test.Extraction;

public class SceneTriggerMissesTests
{
    private static SniffEvent Enter(int second, uint area = 7) => new() { Packet = second, TimeMs = second * 1000, Type = SniffEventType.PlayerEnterAreatrigger, Id = area };
    private static SniffEvent Accept(int second, uint quest) => new() { Packet = second, TimeMs = second * 1000, Type = SniffEventType.QuestAccept, Quest = quest };

    private static SceneTriggerMisses? Find(List<SniffEvent> events, SniffEvent trigger) => SceneTriggerMisses.Find(events,
        [new SceneExtractor.Scene { Sniff = 0, Lines = [], FromPacket = trigger.Packet, ToPacket = trigger.Packet + 1, StartMs = trigger.TimeMs + 500, Trigger = SceneTrigger.Of(trigger) }]);

    [Test]
    public void WhatChangedSinceTheLastMissIsTheCondition()
    {
        var start = Enter(500);
        var found = Find([Accept(10, 1), Enter(100), Enter(200), Enter(210, area: 8), Accept(300, 2), start, Enter(520), Enter(900)], start)!;
        Assert.That(found.Before, Is.EqualTo(new[] { 100, 200 }));
        Assert.That(found.After, Is.EqualTo(new[] { 900 }));
        Assert.That(found.Step!.Quest, Is.EqualTo(2));
    }

    [Test]
    public void NothingChangedSinceTheLastMiss()
    {
        var start = Enter(500);
        Assert.That(Find([Accept(10, 1), Enter(100), start], start)!.Step, Is.Null);
    }

    [Test]
    public void AQuestHasItsOwnConditions()
    {
        var accept = Accept(10, 1);
        Assert.That(Find([accept], accept), Is.Null);
    }
}
