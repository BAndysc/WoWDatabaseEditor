using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using WDE.PacketViewer.Extraction.Drafts;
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
    public void TheSpawnOfTheMainActorWinsOverTheQuest()
    {
        var events = new List<SniffEvent> { Event(1, 1000, "quest_accept", "b", quest: 77), Event(2, 1500, "spawn", "a"), Event(3, 1600, "spawn", "c") };
        var trigger = SceneTrigger.Find(events, "a", new HashSet<string> { "a", "c" }, 3000)!;
        Assert.That((trigger.Kind, trigger.Entry), Is.EqualTo((SceneTriggerKind.Spawn, (uint?)'a')));
        Assert.That(trigger.Description, Does.Contain("quest 77 is accepted"));
        // another actor: the quest is what matters
        trigger = SceneTrigger.Find(events, "x", new HashSet<string> { "x", "c" }, 3000)!;
        Assert.That((trigger.Kind, trigger.Id, trigger.Entry), Is.EqualTo((SceneTriggerKind.QuestAccept, 77u, (uint?)'b')));
        Assert.That(SceneTrigger.Find(events, "a", new HashSet<string> { "a" }, 9000), Is.Null);
    }

    [Test]
    public void CreaturesWhichReactTheSameWayAreNotOneScene()
    {
        SniffEvent Peon(int packet, long time, string guid, string text) => new() { Packet = packet, TimeMs = time, Type = "chat", Guid = guid, Entry = 5, Text = text };
        var events = new List<SniffEvent> { Peon(1, 0, "p1", "Tanks!"), Peon(2, 9000, "p2", "Tanks!"), Peon(3, 9500, "p3", "Why?") };
        var actors = new List<string> { "p1", "p2", "p3" };
        Assert.That(SceneBuilder.RemoveRepeatingActors(actors, events, 1, 3), Is.EqualTo(1));
        Assert.That(actors, Is.EqualTo(new[] { "p1", "p3" }));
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
