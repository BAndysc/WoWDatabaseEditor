using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using WDE.PacketViewer.Extraction.Drafts;
using WDE.PacketViewer.Extraction.Extractors;
using WDE.PacketViewer.Mcp.SniffEvents;
using WDE.PacketViewer.Utils;
using WowPacketParser.Proto;

namespace WDE.PacketViewer.Test.Extraction;

public class SceneFinderTests
{
    private static SniffEvent Event(int packet, long time, SniffEventType type, string guid, string? text = null, uint? quest = null) =>
        new() { Packet = packet, TimeMs = time, Type = type, Guid = guid, Entry = (uint)guid[0], ObjectType = UniversalHighGuid.Creature, Text = text, Quest = quest, Map = 1 };

    private static SniffObjectInfo At(string guid, float x) => new() { Guid = guid, FirstPosition = new[] { x, 0, 0 } };

    [Test]
    public void TalkOfTwoCreaturesWithItsTrigger()
    {
        var events = new List<SniffEvent>
        {
            Event(1, 1000, SniffEventType.QuestAccept, "a", quest: 77), Event(2, 2000, SniffEventType.Emote, "a"), Event(3, 3000, SniffEventType.Chat, "a", "Hello"), Event(4, 9000, SniffEventType.Chat, "b", "Go away"),
            Event(5, 9500, SniffEventType.Chat, "far", "Not a part"), Event(6, 12000, SniffEventType.Move, "a"), Event(7, 60000, SniffEventType.Chat, "a", "Much later")
        };
        var scene = SceneFinder.Find(events, new[] { At("a", 0), At("b", 10), At("far", 500) }, 0).Single();
        Assert.That((scene.FromPacket, scene.ToPacket), Is.EqualTo((2, 6)));
        Assert.That(scene.Actors, Is.EqualTo(new[] { "a", "b" }));
        Assert.That(scene.Trigger?.Description, Is.EqualTo("quest 77 is accepted"));
    }

    [TestCase(11000, 2, "a")]
    [TestCase(30000, 4, "b", Description = "it stands there for a while")]
    public void TheSceneOfASummonBeginsWhenItComes(int line, int fromPacket, string startsWith)
    {
        List<SniffEvent> events = [Event(1, 1000, SniffEventType.Spawn, "a"), Event(2, 1000, SniffEventType.SpellCast, "a"), Event(3, line - 200, SniffEventType.Spawn, "b"),
            Event(4, line - 200, SniffEventType.Move, "b"), Event(5, line, SniffEventType.Chat, "a", "Who dares?"), Event(6, line + 4000, SniffEventType.Chat, "b", "It's over!")];
        var scene = SceneFinder.Find(events, [At("a", 0), At("b", 10)], 0).Single();
        Assert.That((scene.FromPacket, scene.Trigger?.Guid), Is.EqualTo((fromPacket, startsWith)));
    }

    [Test]
    public void WhoSetsOffAndSpeaksIsStillNear()
    {
        var leaves = Event(2, 5000, SniffEventType.Move, "b");
        (leaves.From, leaves.Position, leaves.DurationMs) = ([10, 0, 0], [500, 0, 0], 60_000);
        List<SniffEvent> events = [Event(1, 3000, SniffEventType.Chat, "a", "Go to the farm."), leaves, Event(3, 5100, SniffEventType.Chat, "b", "On it!")];
        Assert.That(SceneFinder.Find(events, [At("a", 0), At("b", 10)], 0).Single().Lines, Has.Count.EqualTo(2));
    }

    [TestCase(6000, SniffEventType.Turn, 1)]
    [TestCase(20000, SniffEventType.Turn, 0, Description = "much later")]
    [TestCase(6000, SniffEventType.CombatEnter, 0, Description = "a fight")]
    public void AnExecutionIsASceneWithOneLine(int castAt, SniffEventType before, int scenes)
    {
        var cast = Event(3, castAt, SniffEventType.SpellCast, "a");
        cast.Targets = ["b"];
        List<SniffEvent> events = [Event(1, 1000, SniffEventType.Chat, "a", "On second thought, I don't care."), Event(2, 5000, before, "a"), cast, Event(4, castAt + 100, SniffEventType.Death, "b")];
        SniffObjectInfo[] objects = [At("a", 0), At("b", 3)];
        foreach (var o in objects)
            (o.ObjectType, o.Entry) = (UniversalHighGuid.Creature, o.Guid[0]);
        var found = SceneFinder.Find(events, objects, 0);
        Assert.That(found, Has.Count.EqualTo(scenes));
        if (scenes > 0)
            Assert.That(found[0].Actors, Is.EqualTo(new[] { "a", "b" }));
    }

    [TestCase(1500, "player", false, 1)]
    [TestCase(4000, "player", false, 0, Description = "much later")]
    [TestCase(1500, null, false, 0, Description = "it speaks to nobody")]
    [TestCase(1500, "player", true, 0, Description = "it says that at other times as well")]
    public void WhoWarnsThePlayerAtAnAreaTriggerPlaysAScene(int spokenAt, string? to, bool saysItAgain, int scenes)
    {
        var line = Event(2, spokenAt, SniffEventType.Chat, "a", "What mongrels dare intrude here?");
        line.Target = to;
        List<SniffEvent> events = [new() { Packet = 1, TimeMs = 1000, Type = SniffEventType.PlayerEnterAreatrigger, Id = 4991 }, line];
        if (saysItAgain)
        {
            events.Add(Event(3, 90_000, SniffEventType.Chat, "a", line.Text));
            events[^1].Target = to;
        }
        Assert.That(SceneFinder.Find(events, [At("a", 0)], 0), Has.Count.EqualTo(scenes));
    }

    [TestCase("player 1", "player 2", 0, Description = "two shopkeepers")]
    [TestCase("player 1", "player 1", 1)]
    [TestCase("b", "player 1", 1, Description = "one speaks to the other")]
    public void WhoSpeaksToAnotherPlayerIsNotOfTheTalk(string first, string second, int scenes)
    {
        SniffEvent one = Event(1, 3000, SniffEventType.Chat, "a", "Welcome."), other = Event(2, 8000, SniffEventType.Chat, "b", "Greetings.");
        (one.Target, other.Target) = (first, second);
        SniffObjectInfo[] objects = [At("a", 0), At("b", 10)];
        foreach (var o in objects)
            (o.ObjectType, o.Entry) = (UniversalHighGuid.Creature, o.Guid[0]);
        Assert.That(SceneFinder.Find([one, other], objects, 0), Has.Count.EqualTo(scenes));
    }

    [TestCase(null, 2)]
    [TestCase("b", 1, Description = "one speaks to another one")]
    public void EachOfAnEntryHasItsOwnRescue(string? target, int scenes)
    {
        const uint wounded = 39270;
        SniffEvent[] events =
        [
            Event(1, 3000, SniffEventType.Chat, "a", "I will follow."), Event(2, 7000, SniffEventType.Chat, "b", "Thank you."), Event(3, 11000, SniffEventType.Chat, "c", "I can't fight any longer."),
            Event(4, 20000, SniffEventType.Chat, "a", "I will leave you now."), Event(5, 30000, SniffEventType.Chat, "b", "I feel much better.")
        ];
        events[0].Target = target;
        SniffObjectInfo[] objects = [At("a", 0), At("b", 10), At("c", 20)];
        foreach (var o in objects)
            (o.ObjectType, o.Entry) = (UniversalHighGuid.Creature, wounded);
        foreach (var e in events)
            e.Entry = wounded;
        Assert.That(SceneFinder.Find(events, objects, 0), Has.Count.EqualTo(scenes));
    }

    [TestCase("c", "c", 1, Description = "both speak to the same creature")]
    [TestCase("b", null, 1)]
    [TestCase(null, "a", 1)]
    [TestCase("player", "player", 0)]
    [TestCase(null, null, 0)]
    public void WhoSpeaksToTheOtherIsNearWhereverItIs(string? first, string? second, int scenes)
    {
        SniffEvent one = Event(1, 3000, SniffEventType.Chat, "a", "Fresh meat for you."), other = Event(2, 9000, SniffEventType.Chat, "b", "More fodder.");
        (one.Target, other.Target) = (first, second);
        SniffObjectInfo[] objects = [At("a", 0), At("b", 500), At("c", 900)];
        foreach (var o in objects)
            (o.ObjectType, o.Entry) = (UniversalHighGuid.Creature, o.Guid[0]);
        Assert.That(SceneFinder.Find([one, other], objects, 0), Has.Count.EqualTo(scenes));
    }

    private static SeenScene Play(params (string Guid, string Text)[] lines) => new()
    {
        Sniff = 0, FromPacket = 0, ToPacket = 1, StartMs = 0, Lines = [.. lines.Select((l, i) => Event(i, i * 1000, SniffEventType.Chat, l.Guid, l.Text))]
    };

    [Test]
    public void LinesOfSeveralCreaturesOfAnEntryAreNoSceneWhenTheyChange()
    {
        var scene = Play(("a1", "Help!"), ("a2", "Thanks."), ("a3", "Get me out!"));
        Assert.That(SceneDoubts.Find([scene, Play(("a4", "Thanks."), ("a1", "Help!"))], []), Is.Not.Null);
        Assert.That(SceneDoubts.Find([scene, Play(("a4", "Help!"), ("a5", "Get me out!"))], []), Is.Null);
        Assert.That(SceneDoubts.Find([Play(("a", "Help!"), ("b", "Thanks.")), Play(("b", "Thanks."), ("a", "Help!"))], []), Is.Null);
    }

    [TestCase(4000, true)]
    [TestCase(500, false, Description = "it was on its way before the scene, too")]
    public void WhatCarriesAnActorBelongsToTheSceneWhenItSetsOff(long firstMove, bool isActor)
    {
        var harness = new UniversalGuid { Entry = 45436, Type = UniversalHighGuid.Creature };
        var guid = harness.ToHexString();
        var events = new List<SniffEvent>
        {
            Event(2, 3000, SniffEventType.Chat, "a", "Shotgun!"), Event(4, 5000, SniffEventType.Move, guid), Event(5, 9000, SniffEventType.Chat, "a", "Here we are!")
        };
        events.Insert(firstMove < events[0].TimeMs ? 0 : 1, Event(firstMove < events[0].TimeMs ? 1 : 3, firstMove, SniffEventType.Move, guid));
        SniffObjectInfo[] objects = [new() { Guid = "a", FirstPosition = [0, 0, 0], ObjectType = UniversalHighGuid.Creature, RidesOn = harness }, new() { Guid = guid, ObjectType = UniversalHighGuid.Creature }];
        Assert.That(SceneFinder.Find(events, objects, 0).Single().Actors, Is.EqualTo(isActor ? ["a", guid] : new[] { "a" }));
    }

    /// <summary>The gryphon says nothing, but it brings the speaker home after the last line.</summary>
    [Test]
    public void ItGoesOnUntilTheRideIsOver()
    {
        var gryphon = new UniversalGuid { Entry = 42962, Type = UniversalHighGuid.Vehicle };
        var guid = gryphon.ToHexString();
        List<SniffEvent> events = [Event(1, 3000, SniffEventType.Chat, "a", "You are worth too much!"), Event(2, 4000, SniffEventType.Move, guid), Event(3, 9000, SniffEventType.Chat, "a", "Interesting."),
            Event(4, 15000, SniffEventType.MoveRandom, guid), Event(5, 20000, SniffEventType.MoveRandom, guid), Event(6, 27000, SniffEventType.Despawn, guid), Event(7, 45000, SniffEventType.Move, guid)];
        SniffObjectInfo[] objects = [new() { Guid = "a", FirstPosition = [0, 0, 0], ObjectType = UniversalHighGuid.Creature, RidesOn = gryphon }, new() { Guid = guid, ObjectType = UniversalHighGuid.Vehicle }];
        Assert.That(SceneFinder.Find(events, objects, 0).Single().ToPacket, Is.EqualTo(6));
    }

    [TestCase(SniffEventType.CombatExit, 1500, new[] { 1, 2, 5 }, Description = "it goes on with what it said before the fight")]
    [TestCase(SniffEventType.CombatExit, 15000, new[] { 1, 2 }, Description = "too long ago")]
    [TestCase(SniffEventType.Death, 1500, new[] { 1, 2 }, Description = "the line of its death")]
    public void ALineAfterTheFightCanBeOfTheTalk(SniffEventType end, int fightMs, int[] lines)
    {
        var events = new List<SniffEvent>
        {
            Event(1, 1000, SniffEventType.Chat, "a", "Prophet!"), Event(2, 7000, SniffEventType.Chat, "a", "Release them!"), Event(3, 14000, SniffEventType.CombatEnter, "a"),
            Event(4, 14000 + fightMs, end, "a"), Event(5, 14100 + fightMs, SniffEventType.Chat, "a", "Thank you.")
        };
        Assert.That(SceneFinder.Find(events, [At("a", 0)], 0).Single().Lines.Select(l => l.Packet), Is.EqualTo(lines));
    }

    [TestCase(false, 5)]
    [TestCase(true, 3, Description = "it jumped before the scene, too: that is no part of it")]
    public void ItEndsWithTheLastNewThingWhichTheActorsDo(bool isHabit, int lastPacket)
    {
        var events = new List<SniffEvent> { Event(2, 3000, SniffEventType.Chat, "a", "Hello"), Event(3, 9000, SniffEventType.Chat, "a", "Go away"), Event(4, 16000, SniffEventType.Jump, "a"), Event(5, 23000, SniffEventType.Jump, "a") };
        if (isHabit)
            events = [Event(1, 1000, SniffEventType.Jump, "a"), events[0], events[1], Event(5, 23000, SniffEventType.Jump, "a")];
        Assert.That(SceneFinder.Find(events, [At("a", 0)], 0).Single().ToPacket, Is.EqualTo(lastPacket));
    }

    [TestCase(11000, 2, Description = "the last line had to be read first")]
    [TestCase(13000, 1)]
    public void AfterTheLastLineThePauseCanBeLonger(int pauseMs, int lastPacket)
    {
        List<SniffEvent> events = [Event(0, 0, SniffEventType.Chat, "a", "Hello"), Event(1, 2000, SniffEventType.Chat, "a", "A long line"), Event(2, 2000 + pauseMs, SniffEventType.Jump, "a")];
        Assert.That(SceneFinder.Find(events, [At("a", 0)], 0).Single().ToPacket, Is.EqualTo(lastPacket));
    }

    [TestCase(SniffEventType.Jump, new[] { "a", "b" })]
    [TestCase(SniffEventType.Move, new[] { "a" }, Description = "it only walks by")]
    [TestCase(SniffEventType.Death, new[] { "a" })]
    public void WhoIsSpokenToAndActsIsAnActor(SniffEventType does, string[] actors)
    {
        var hello = Event(1, 3000, SniffEventType.Chat, "a", "Jump!");
        hello.Target = "b";
        var objects = new[] { At("a", 0), At("b", 10) };
        foreach (var o in objects)
            (o.ObjectType, o.Entry) = (UniversalHighGuid.Creature, o.Guid[0]);
        var scene = SceneFinder.Find([hello, Event(2, 5000, does, "b"), Event(2, 5000, does == SniffEventType.Death ? SniffEventType.SpellCast : does, "b"), Event(3, 9000, SniffEventType.Chat, "a", "Go away")], objects, 0).Single();
        Assert.That(scene.Actors, Is.EqualTo(actors));
    }

    [TestCase(null, new[] { "a", "helper" })]
    [TestCase(51920u, new[] { "a" }, Description = "the cast summons it")]
    public void WhoComesAndGoesWithTheLinesIsAnActorToSummon(uint? spell, string[] actors)
    {
        SniffObjectInfo[] objects = [At("a", 0), At("helper", 10)];
        foreach (var o in objects)
            (o.ObjectType, o.Entry, o.Spawned, o.CreatedBySpell) = (UniversalHighGuid.Creature, o.Guid[0], o.Guid == "helper", o.Guid == "helper" ? spell : null);
        var scene = SceneFinder.Find([Event(1, 2800, SniffEventType.Spawn, "helper"), Event(2, 3000, SniffEventType.Chat, "a", "I need a papaya!"),
            Event(3, 9000, SniffEventType.Chat, "a", "Good job!"), Event(4, 9200, SniffEventType.Despawn, "helper")], objects, 0).Single();
        Assert.That(scene.Actors, Is.EqualTo(actors));
        Assert.That((scene.FromPacket, scene.ToPacket), Is.EqualTo(spell == null ? (1, 4) : (2, 3)));
    }

    [TestCase(1, true)]
    [TestCase(8, false, Description = "they come all the time")]
    public void WhoComesAlsoWithoutTheLinesIsNoActor(int others, bool isActor)
    {
        SniffObjectInfo[] objects = [At("a", 0), At("helper", 10)];
        foreach (var o in objects)
            (o.ObjectType, o.Entry, o.Spawned) = (UniversalHighGuid.Creature, o.Guid[0], o.Guid == "helper");
        List<SniffEvent> events = [Event(1, 2800, SniffEventType.Spawn, "helper"), Event(2, 3000, SniffEventType.Chat, "a", "I need a papaya!"),
            Event(3, 9000, SniffEventType.Chat, "a", "Good job!"), Event(4, 9200, SniffEventType.Despawn, "helper")];
        for (int i = 0; i < others; ++i)
            events.Add(Event(5 + i, 100_000 + i * 20_000, SniffEventType.Spawn, $"h{i}"));
        Assert.That(SceneFinder.Find(events, objects, 0).Single().Actors, Is.EqualTo(isActor ? new[] { "a", "helper" } : ["a"]));
    }

    [TestCase(7u, 8u, 2)]
    [TestCase(7u, 7u, 1, Description = "the player only runs around there")]
    [TestCase(7u, null, 1)]
    public void ALineAtEachPlaceIsASceneOfItsOwn(uint first, uint? second, int scenes)
    {
        List<SniffEvent> events = [new SniffEvent { Packet = 1, TimeMs = 1000, Type = SniffEventType.PlayerEnterAreatrigger, Id = first }, Event(2, 1400, SniffEventType.Chat, "a", "Geist... disgusting."),
            new SniffEvent { Packet = 3, TimeMs = 13000, Type = SniffEventType.PlayerEnterAreatrigger, Id = second }, Event(4, 13600, SniffEventType.Chat, "a", "They use those runes.")];
        if (second == null)
            events.RemoveAt(2);
        Assert.That(SceneFinder.Find(events, [At("a", 0)], 0), Has.Count.EqualTo(scenes));
    }

    [TestCase("a", new[] { 4, 5 })]
    [TestCase("b", new[] { 1, 4, 5 }, Description = "somebody else has the quest: the talk just goes on")]
    public void TheAnswerToAQuestBeginsAnotherScene(string giver, int[] lines)
    {
        var events = new List<SniffEvent>
        {
            Event(1, 1000, SniffEventType.Chat, "a", "%s moans"), Event(2, 4000, SniffEventType.Move, "a"), Event(3, 7000, SniffEventType.QuestReward, giver, quest: 77),
            Event(4, 8500, SniffEventType.Chat, "a", "Schlemiel!"), Event(5, 11000, SniffEventType.Chat, "c", "Huh?")
        };
        var scene = SceneFinder.Find(events, [At("a", 0), At("b", 10), At("c", 10)], 0).Single();
        Assert.That(scene.Lines.Select(l => l.Packet), Is.EqualTo(lines));
    }

    [TestCase(8000, 1, Description = "it still casts what it began before the quest")]
    [TestCase(6500, 2, Description = "the cast is over before the quest")]
    public void TheNextQuestDoesNotEndASceneInTheMiddleOfACast(long castEnds, int scenes)
    {
        const uint trance = 5017;
        List<SniffEvent> events =
        [
            Event(1, 1000, SniffEventType.QuestReward, "a", quest: 76), Event(2, 1100, SniffEventType.Chat, "a", "%s enters a trance"), Event(3, 1200, SniffEventType.SpellCastStart, "a"),
            Event(5, 7000, SniffEventType.QuestAccept, "a", quest: 77), Event(castEnds < 7000 ? 4 : 6, castEnds, SniffEventType.SpellCast, "a"), Event(7, 8100, SniffEventType.Chat, "a", "Argh!"),
            Event(8, 9500, SniffEventType.Chat, "a", "It is beyond my skill")
        ];
        events.ForEach(e => e.Spell = e.Type is SniffEventType.SpellCastStart or SniffEventType.SpellCast ? trance : null);
        events.Sort((one, other) => one.Packet.CompareTo(other.Packet));
        Assert.That(SceneFinder.Find(events, [At("a", 0)], 0), Has.Count.EqualTo(scenes));
    }

    [TestCase(true, 1, Description = "it still reads the book which the first quest was about")]
    [TestCase(false, 2)]
    public void TheNextQuestDoesNotEndASceneInTheMiddleOfAPlay(bool reads, int scenes)
    {
        const uint reading = 69;
        List<SniffEvent> events =
        [
            // (the line comes one packet before the reward, at the same time)
            Event(1, 1000, SniffEventType.Chat, "a", "%s reads the journal"), Event(2, 1000, SniffEventType.QuestReward, "a", quest: 76), Event(3, 1300, SniffEventType.EmoteState, "a"),
            Event(4, 6500, SniffEventType.QuestAccept, "a", quest: 77), Event(5, 7900, SniffEventType.EmoteState, "a"), Event(6, 8000, SniffEventType.Chat, "a", "Astounding!")
        ];
        events[2].Id = reads ? reading : 0;
        Assert.That(SceneFinder.Find(events, [At("a", 0)], 0), Has.Count.EqualTo(scenes));
    }

    [TestCase(true, false, 1)]
    [TestCase(false, false, 0, Description = "nothing tells why it says it")]
    [TestCase(true, true, 0, Description = "it says it all the time")]
    public void OneLineIsASceneWhenItAnswersToAQuest(bool isQuest, bool saysItAgain, int scenes)
    {
        var events = new List<SniffEvent> { Event(1, 1000, isQuest ? SniffEventType.QuestAccept : SniffEventType.GossipHello, "a", quest: 77), Event(2, 1100, SniffEventType.Chat, "a", "Good luck!") };
        if (saysItAgain)
            events.Add(Event(3, 90000, SniffEventType.Chat, "a", "Good luck!"));
        Assert.That(SceneFinder.Find(events, [At("a", 0)], 0), Has.Count.EqualTo(scenes));
    }

    [Test]
    public void ItBeginsWithWhatComesAtOnceAfterTheTrigger()
    {
        var events = new List<SniffEvent>
        {
            Event(1, 900, SniffEventType.NpcFlagsChanged, "a"), Event(2, 1000, SniffEventType.QuestAccept, "a", quest: 77), Event(3, 1000, SniffEventType.NpcFlagsChanged, "a"),
            Event(4, 3000, SniffEventType.Chat, "a", "Hello"), Event(5, 9000, SniffEventType.Chat, "a", "Go away")
        };
        Assert.That(SceneFinder.Find(events, new[] { At("a", 0) }, 0).Single().FromPacket, Is.EqualTo(3));
    }

    [Test]
    public void TheSpawnOfTheMainActorWinsOverTheQuest()
    {
        var events = new List<SniffEvent> { Event(1, 1000, SniffEventType.QuestAccept, "b", quest: 77), Event(2, 1500, SniffEventType.Spawn, "a"), Event(3, 1600, SniffEventType.Spawn, "c") };
        var trigger = SceneTrigger.Find(events, "a", new HashSet<string> { "a", "c" }, 3000)!;
        Assert.That((trigger.Kind, trigger.Entry), Is.EqualTo((SceneTriggerKind.Spawn, (uint?)'a')));
        Assert.That(trigger.Description, Does.Contain("quest 77 is accepted"));
        Assert.That(trigger.Cause, Does.Not.Contain("quest"), "another quest can bring it the next time");
        // another actor: the quest is what matters
        trigger = SceneTrigger.Find(events, "x", new HashSet<string> { "x", "c" }, 3000)!;
        Assert.That((trigger.Kind, trigger.Id, trigger.Entry), Is.EqualTo((SceneTriggerKind.QuestAccept, 77u, (uint?)'b')));
        Assert.That(SceneTrigger.Find(events, "a", new HashSet<string> { "a" }, 9000)!.Kind, Is.EqualTo(SceneTriggerKind.Spawn), "it was silent since then");
        Assert.That(SceneTrigger.Find(events, "a", new HashSet<string> { "a" }, 60000), Is.Null);
    }

    [TestCase(SceneTriggerKind.Spawn, 5000, true)]
    [TestCase(SceneTriggerKind.Spawn, 90000, false, Description = "too long after it")]
    [TestCase(SceneTriggerKind.QuestAccept, 5000, false, Description = "something else starts it")]
    public void ASceneWhoseSpeakerComesDuringAnotherOneGoesOnWithIt(SceneTriggerKind kind, long startedAt, bool isChain)
    {
        SeenScene Of(long time, SceneTrigger? trigger, string speaker) => new()
        {
            Sniff = 0, FromPacket = (int)time, ToPacket = (int)time, StartMs = time, Trigger = trigger,
            Lines = [Event(1, time, SniffEventType.Chat, speaker, "One"), Event(2, time + 1000, SniffEventType.Chat, "b", "Two")]
        };
        var first = Of(0, null, "a");
        var next = Of(startedAt + 20000, new SceneTrigger { Kind = kind, Id = 0, Description = "", TimeMs = startedAt }, "c");
        Assert.That(SceneChains.Before([next], [first, next]), isChain ? Is.SameAs(first) : Is.Null);
        Assert.That(SceneChains.Before([next, first], [first, next]), Is.Null, "the same scene once more");
    }

    [TestCase(SceneTriggerKind.AreaTrigger, 40000u, true)]
    [TestCase(SceneTriggerKind.AreaTrigger, 20000u, false, Description = "it arrived long before")]
    [TestCase(SceneTriggerKind.QuestReward, 40000u, false, Description = "the player starts it")]
    public void WhoWalksFromOneSceneToTheNextStartsIt(SceneTriggerKind kind, uint walked, bool isArrival)
    {
        SeenScene Of(long time, SceneTrigger? trigger, string listener) => new()
        {
            Sniff = 0, FromPacket = (int)time, ToPacket = (int)time, StartMs = time, Trigger = trigger,
            Lines = [Event(1, time, SniffEventType.Chat, listener, "One"), Event(2, time + 1000, SniffEventType.Chat, "w", "Two")]
        };
        var walk = Event(3, 10000, SniffEventType.Move, "w");
        walk.DurationMs = walked;
        SeenScene first = Of(0, null, "a"), next = Of(50000, new SceneTrigger { Kind = kind, Id = 1, Description = "", TimeMs = 49900 }, "b");

        var arrival = SceneChains.ArrivalFrom([next], [first, next], [walk]);

        Assert.That(arrival?.Scene, isArrival ? Is.SameAs(first) : Is.Null);
    }

    [Test]
    public void CreaturesWhichReactTheSameWayAreNotOneScene()
    {
        SniffEvent Peon(int packet, long time, string guid, string text) => new() { Packet = packet, TimeMs = time, Type = SniffEventType.Chat, Guid = guid, Entry = 5, Text = text };
        var events = new List<SniffEvent> { Peon(1, 0, "p1", "Tanks!"), Peon(2, 9000, "p2", "Tanks!"), Peon(3, 9500, "p3", "Why?") };
        var actors = new List<string> { "p1", "p2", "p3" };
        Assert.That(SceneBuilder.RemoveRepeatingActors(actors, events, 1, 3), Is.EqualTo(1));
        Assert.That(actors, Is.EqualTo(new[] { "p1", "p3" }));
    }

    [Test]
    public void TalksOfOthersAreScenesOfTheirOwn()
    {
        List<SniffEvent> Talks(bool isAnswer)
        {
            var events = new List<SniffEvent>
            {
                Event(1, 1000, SniffEventType.Chat, "a", "Are they there?"), Event(2, 3000, SniffEventType.Chat, "b", "All but one"),
                Event(3, 20000, SniffEventType.Chat, "c", "The siege"), Event(4, 35000, SniffEventType.Chat, "d", "I hope so")
            };
            if (isAnswer)
                events[2].Target = "b";
            return events;
        }
        SniffObjectInfo[] objects = [At("a", 0), At("b", 5), At("c", 20), At("d", 25)];
        Assert.That(SceneFinder.Find(Talks(false), objects, 0).Select(s => string.Concat(s.Actors)), Is.EqualTo(new[] { "ab" }));
        Assert.That(SceneFinder.Find(Talks(true), objects, 0).Select(s => string.Concat(s.Actors)), Is.EqualTo(new[] { "abc" }));
    }

    [Test]
    public void WhoComesAfterTheLastOneIsGoneIsInTheNextScene()
    {
        var events = new List<SniffEvent>
        {
            Event(1, 1000, SniffEventType.Chat, "a1", "Hello"), Event(2, 3000, SniffEventType.Chat, "a1", "Bye"), Event(3, 4000, SniffEventType.Despawn, "a1"),
            Event(4, 7000, SniffEventType.Spawn, "a2"), Event(5, 8000, SniffEventType.Chat, "a2", "Hello"), Event(6, 9000, SniffEventType.Chat, "a2", "Bye")
        };
        Assert.That(SceneFinder.Find(events, [At("a1", 0), At("a2", 5)], 0).Select(s => s.Actors.Single()), Is.EqualTo(new[] { "a1", "a2" }));
    }

    [Test]
    public void WhoWasOutOfSightBeforeStillHasOneTalk()
    {
        var events = new List<SniffEvent>
        {
            Event(1, 1000, SniffEventType.Despawn, "a"), Event(2, 5000, SniffEventType.InRange, "a"),
            Event(3, 8000, SniffEventType.Chat, "a", "Hello"), Event(4, 9000, SniffEventType.Chat, "a", "How are you?"), Event(5, 10000, SniffEventType.Chat, "a", "Bye")
        };
        Assert.That(SceneFinder.Find(events, [At("a", 0)], 0).Single().Lines, Has.Count.EqualTo(3));
    }

    [Test]
    public void ATalkWhichBeginsAgainIsPlayedTwice()
    {
        var events = new List<SniffEvent>
        {
            Event(1, 1000, SniffEventType.Chat, "a", "Hello"), Event(2, 3000, SniffEventType.Chat, "b", "Hi"), Event(3, 5000, SniffEventType.Chat, "a", "Bye"), Event(4, 5500, SniffEventType.Jump, "a"),
            Event(5, 9000, SniffEventType.Turn, "a"), Event(6, 10000, SniffEventType.Chat, "a", "Hello"), Event(7, 12000, SniffEventType.Chat, "b", "Hi"), Event(8, 14000, SniffEventType.Chat, "a", "Bye")
        };
        var plays = SceneFinder.Find(events, [At("a", 0), At("b", 5)], 0);
        Assert.That(plays.Select(p => (p.Lines.Count, p.StartMs)), Is.EqualTo(new[] { (3, 1000L), (3, 10000L) }));
        Assert.That(plays[0].ToPacket, Is.LessThan(6));
        Assert.That(plays[1].FromPacket, Is.GreaterThan(3));
    }

    [Test]
    public void LinesAfterTheSpawnAreRandomOnes()
    {
        SniffEvent Peon(int packet, long time, string guid, string? text = null) => new() { Packet = packet, TimeMs = time, Type = text == null ? SniffEventType.Spawn : SniffEventType.Chat, Guid = guid, Entry = 5, Text = text };
        var events = new List<SniffEvent>
        {
            Peon(1, 0, "p1"), Peon(2, 1000, "p1", "Tanks!"), Peon(3, 9000, "p2"), Peon(4, 11000, "p2", "Me go"), Peon(5, 12000, "late"), Peon(6, 20000, "late", "Hm"),
            Peon(7, 30000, "talks"), Peon(8, 31000, "talks", "One"), Peon(9, 33000, "talks", "Two")
        };
        var lines = StartLines.Find(events, "p1", 5)!;
        Assert.That(lines.Actors, Is.EqualTo(new[] { "p2" }));
        Assert.That(lines.Lines.Select(l => l.Text), Is.EqualTo(new[] { "Me go" }));
        Assert.That(StartLines.Find(events, "talks", 5), Is.Null);
    }

    [TestCase(SniffEventType.PlayerSpellClick, 1)]
    [TestCase(SniffEventType.Turn, null, Description = "nothing starts the lines")]
    public void LinesAfterAClickAreRandomOnes(SniffEventType start, int? others)
    {
        SniffEvent Civilian(int packet, long time, string guid, string? text = null) => new() { Packet = packet, TimeMs = time, Type = text == null ? start : SniffEventType.Chat, Guid = guid, Entry = 5, Text = text };
        var events = new List<SniffEvent> { Civilian(1, 0, "p1"), Civilian(2, 500, "p1", "Is it true?"), Civilian(3, 9000, "p2"), Civilian(4, 9600, "p2", "Madness!") };
        Assert.That(StartLines.Find(events, "p1", 5)?.Lines.Count, Is.EqualTo(others));
    }

    /// <summary>The player heals one wounded after another, and each says something else.</summary>
    [TestCase(80987u, false, 1)]
    [TestCase(5u, false, null, Description = "another spell")]
    [TestCase(80987u, true, null, Description = "it speaks in its fight")]
    public void LinesAfterAHitAreRandomOnes(uint secondSpell, bool fights, int? others)
    {
        SniffEvent Hit(int packet, long time, string guid, uint spell) => new() { Packet = packet, TimeMs = time, Type = SniffEventType.SpellCast, Guid = "player", ObjectType = UniversalHighGuid.Player, Spell = spell, Targets = [guid] };
        SniffEvent Says(int packet, long time, string guid, string text) => new() { Packet = packet, TimeMs = time, Type = SniffEventType.Chat, Guid = guid, Entry = 5, Text = text, InCombat = fights };
        var events = new List<SniffEvent> { Hit(1, 0, "p1", 80987), Says(2, 2700, "p1", "What happened?"), Hit(3, 9000, "p2", secondSpell), Says(4, 12200, "p2", "Thank you!") };
        Assert.That(StartLines.Find(events, "p1", 5)?.Lines.Count, Is.EqualTo(others));
    }

    [TestCase(SniffEventType.GossipSelect, SniffEventType.Death, 1, Description = "the option kills it")]
    [TestCase(SniffEventType.GossipSelect, SniffEventType.CombatEnter, 1, Description = "the option makes it angry")]
    [TestCase(SniffEventType.GossipHello, SniffEventType.Death, 0)]
    public void TheAnswerToAnOptionIsNoLineOfTheFightAfterIt(SniffEventType deed, SniffEventType then, int scenes)
    {
        List<SniffEvent> events = [Event(1, 1000, deed, "a"), Event(2, 1300, SniffEventType.Chat, "a", "Paratroopers?!"), Event(3, 3000, then, "a")];
        Assert.That(SceneFinder.Find(events, [At("a", 0)], 0), Has.Count.EqualTo(scenes));
    }

    [Test]
    public void LinesOfAFightAreNoScene()
    {
        var events = new List<SniffEvent>
        {
            Event(1, 1000, SniffEventType.Chat, "a", "Die!"), Event(2, 2000, SniffEventType.CombatEnter, "a"), Event(3, 9000, SniffEventType.Chat, "a", "Beg!"), Event(4, 20000, SniffEventType.Chat, "a", "Argh"), Event(5, 20500, SniffEventType.Death, "a")
        };
        Assert.That(SceneFinder.Find(events, new[] { At("a", 0) }, 0), Is.Empty);
    }
}
