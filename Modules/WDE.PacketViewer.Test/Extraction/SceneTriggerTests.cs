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
}
