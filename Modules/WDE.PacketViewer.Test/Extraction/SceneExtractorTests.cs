using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using WDE.PacketViewer.Extraction.Extractors;
using WDE.PacketViewer.Mcp.SniffEvents;

namespace WDE.PacketViewer.Test.Extraction;

public class SceneExtractorTests
{
    private static SniffEvent Event(int packet, long time, string type, string guid, string? text = null, uint? quest = null) =>
        new() { Packet = packet, TimeMs = time, Type = type, Guid = guid, Entry = (uint)guid[0], ObjectType = "Creature", Text = text, Quest = quest, Map = 1 };

    private static SniffObjectInfo At(string guid, float x) => new() { Guid = guid, FirstPosition = new[] { x, 0, 0 } };

    [Test]
    public void TalkOfTwoCreaturesWithItsTrigger()
    {
        var events = new List<SniffEvent>
        {
            Event(1, 1000, "quest_accept", "a", quest: 77), Event(2, 2000, "emote", "a"), Event(3, 3000, "chat", "a", "Hello"), Event(4, 9000, "chat", "b", "Go away"),
            Event(5, 9500, "chat", "far", "Not a part"), Event(6, 12000, "move", "a"), Event(7, 60000, "chat", "a", "Much later")
        };
        var scene = SceneExtractor.Find(events, new[] { At("a", 0), At("b", 10), At("far", 500) }, 0).Single();
        Assert.That((scene.FromPacket, scene.ToPacket), Is.EqualTo((2, 6)));
        Assert.That(scene.Actors, Is.EqualTo(new[] { "a", "b" }));
        Assert.That(scene.Trigger, Is.EqualTo("quest 77 is accepted"));
    }

    [Test]
    public void LinesOfAFightAreNoScene()
    {
        var events = new List<SniffEvent>
        {
            Event(1, 1000, "chat", "a", "Die!"), Event(2, 2000, "combat_enter", "a"), Event(3, 9000, "chat", "a", "Beg!"), Event(4, 20000, "chat", "a", "Argh"), Event(5, 20500, "death", "a")
        };
        Assert.That(SceneExtractor.Find(events, new[] { At("a", 0) }, 0), Is.Empty);
    }
}
