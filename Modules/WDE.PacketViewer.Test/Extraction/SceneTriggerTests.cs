using System.Collections.Generic;
using NUnit.Framework;
using WDE.PacketViewer.Extraction.Drafts;
using WDE.PacketViewer.Mcp.SniffEvents;
using WowPacketParser.Proto;

namespace WDE.PacketViewer.Test.Extraction;

public class SceneTriggerTests
{
    /// <summary>The player opens a chest on the way to the boss.</summary>
    [TestCase(true, SceneTriggerKind.AreaTrigger)]
    [TestCase(false, SceneTriggerKind.UseGameObject)]
    public void AnObjectWithLootStartsNoScene(bool hasLoot, SceneTriggerKind kind)
    {
        const string chest = "chest";
        List<SniffEvent> events =
        [
            new SniffEvent { Packet = 1, TimeMs = 1000, Type = SniffEventType.PlayerEnterAreatrigger, Id = 5140 },
            new SniffEvent { Packet = 2, TimeMs = 2000, Type = SniffEventType.PlayerUseGameobject, Guid = chest, Entry = 9, ObjectType = UniversalHighGuid.GameObject }
        ];
        if (hasLoot)
            events.Add(new SniffEvent { Packet = 3, TimeMs = 3000, Type = SniffEventType.Loot, Guid = chest });
        Assert.That(SceneTrigger.Find(events, "boss", new HashSet<string>(), 4000)!.Kind, Is.EqualTo(kind));
    }

    [TestCase(true, SceneTriggerKind.AreaTrigger)]
    [TestCase(false, SceneTriggerKind.UseGameObject)]
    public void WhatHappensBeforeEachPlayStartsTheScene(bool entersAgain, SceneTriggerKind kind)
    {
        List<SniffEvent> events =
        [
            new SniffEvent { Packet = 1, TimeMs = 1000, Type = SniffEventType.PlayerEnterAreatrigger, Id = 7984 },
            new SniffEvent { Packet = 2, TimeMs = 1100, Type = SniffEventType.PlayerUseGameobject, Guid = "statue", Entry = 9, ObjectType = UniversalHighGuid.GameObject },
            new SniffEvent { Packet = 3, TimeMs = 1300, Type = SniffEventType.Chat, Guid = "guard", Text = "Halt!" }
        ];
        if (entersAgain)
            events.Add(new SniffEvent { Packet = 4, TimeMs = 60000, Type = SniffEventType.PlayerEnterAreatrigger, Id = 7984 });
        events.Add(new SniffEvent { Packet = 5, TimeMs = 60300, Type = SniffEventType.Chat, Guid = "guard", Text = "Halt!" });
        Assert.That(SceneTrigger.Find(events, "guard", new HashSet<string>(), 1300)!.Kind, Is.EqualTo(kind));
    }
}
