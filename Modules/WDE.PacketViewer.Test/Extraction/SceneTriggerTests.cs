using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using WDE.PacketViewer.Extraction.Drafts;
using WDE.PacketViewer.Mcp.SniffEvents;
using WowPacketParser.Proto;

namespace WDE.PacketViewer.Test.Extraction;

public class SceneTriggerTests
{
    [TestCase(28176u, 28176u, 28176u)]
    [TestCase(28176u, 27507u, null, Description = "it can be for each of them")]
    public void TheQuestOfASceneIsTheOneWhichGetsSomething(uint first, uint second, uint? expected)
    {
        SniffEvent Credit(int packet, uint quest) => new() { Type = SniffEventType.QuestKillCredit, Packet = packet, TimeMs = packet * 100, Quest = quest };
        var start = new SceneTrigger { Kind = SceneTriggerKind.AreaTrigger, Id = 6470, TimeMs = 200, Description = "" };
        Assert.That(SceneQuests.OnlyOne([Credit(1, 5), Credit(3, first), Credit(4, second), Credit(9, 6)], start, 5), Is.EqualTo(expected));
    }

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

    [TestCase(2, SceneTriggerKind.QuestReward, Description = "the window opens and takes the quest in one packet")]
    [TestCase(3, SceneTriggerKind.QuestAccept, Description = "the player takes it")]
    public void AQuestWhichIsTakenByItselfStartsNothing(int acceptPacket, SceneTriggerKind kind)
    {
        const string chief = "chief";
        List<SniffEvent> events =
        [
            new SniffEvent { Packet = 1, TimeMs = 1000, Type = SniffEventType.QuestReward, Guid = chief, Quest = 24769 },
            new SniffEvent { Packet = 2, TimeMs = 1150, Type = SniffEventType.QuestDetails, Guid = chief, Quest = 25064 },
            new SniffEvent { Packet = acceptPacket, TimeMs = 1150, Type = SniffEventType.QuestAccept, Guid = chief, Quest = 25064 }
        ];
        Assert.That(SceneTrigger.Find(events, chief, new HashSet<string>(), 1200)!.Kind, Is.EqualTo(kind));
    }

    /// <summary>The gossip teleports the player into it.</summary>
    [Test]
    public void AnAreaTriggerFarAwayStartsNothing()
    {
        List<SniffEvent> events =
        [
            new SniffEvent { Packet = 1, TimeMs = 1000, Type = SniffEventType.GossipSelect, Id = 11209 },
            new SniffEvent { Packet = 2, TimeMs = 1100, Type = SniffEventType.PlayerEnterAreatrigger, Id = 9095 }
        ];
        Assert.That(SceneTrigger.Find(events, "shin", new HashSet<string>(), 1200)!.Kind, Is.EqualTo(SceneTriggerKind.AreaTrigger));
        Assert.That(SceneTrigger.Find(events, "shin", new HashSet<string>(), 1200, _ => true)!.Kind, Is.EqualTo(SceneTriggerKind.GossipSelect));
    }

    [TestCase(9f, 0.4f, 1)]
    [TestCase(60f, 12f, 15)]
    [TestCase(9f, null, 1, Description = "the last hit came later")]
    [TestCase(9f, 100f, 1, Description = "it gets all of its health back")]
    [TestCase(60f, 55f, null, Description = "it is not beaten")]
    [TestCase(60f, null, null)]
    public void WhoChangesTheFactionWithoutHealthGivesUp(float before, float? after, int? healthPct)
    {
        const string bandit = "bandit";
        List<SniffEvent> events =
        [
            new SniffEvent { TimeMs = 1000, Type = SniffEventType.CombatEnter, Guid = bandit },
            new SniffEvent { TimeMs = 5000, Type = SniffEventType.SpellCast, Guid = bandit, HealthPct = before },
            new SniffEvent { TimeMs = 20000, Type = SniffEventType.FactionChanged, Guid = bandit, Entry = 8 },
            new SniffEvent { TimeMs = 20110, Type = SniffEventType.Chat, Guid = bandit, Text = "You got me!", HealthPct = after }
        ];
        var trigger = SceneTrigger.Find(events, bandit, new HashSet<string>(), 20110);
        Assert.That((trigger?.Kind, trigger?.HealthPct), Is.EqualTo((healthPct == null ? (SceneTriggerKind?)null : SceneTriggerKind.LowHealth, healthPct)));
    }

    [TestCase(42f, 4.6f, 5)]
    [TestCase(42f, 38f, null)]
    [TestCase(11.5f, 100f, 1, Description = "it got all of it back before the change")]
    public void TheHealthOfTheChangeCounts(float before, float change, int? healthPct)
    {
        const string boss = "boss";
        List<SniffEvent> events =
        [
            new SniffEvent { TimeMs = 1000, Type = SniffEventType.CombatEnter, Guid = boss },
            new SniffEvent { TimeMs = 5000, Type = SniffEventType.SpellCast, Guid = boss, Entry = 8, HealthPct = before },
            new SniffEvent { TimeMs = 9000, Type = SniffEventType.FactionChanged, Guid = boss, Entry = 8, HealthPct = change }
        ];
        Assert.That(SceneTrigger.Find(events, boss, new HashSet<string>(), 9000)?.HealthPct, Is.EqualTo(healthPct));
    }

    /// <summary>The sniff only shows it with all of its health: before the last hit, and after it healed itself.</summary>
    [TestCase(9000, 1)]
    [TestCase(6000, null, Description = "that spell has nothing to do with the change")]
    public void WhoHealsItselfAndChangesTheFactionGivesUp(long healsAt, int? healthPct)
    {
        const string boss = "boss";
        List<SniffEvent> events =
        [
            new SniffEvent { TimeMs = 1000, Type = SniffEventType.CombatEnter, Guid = boss },
            new SniffEvent { TimeMs = 5000, Type = SniffEventType.SpellCast, Guid = boss, Entry = 8, HealthPct = 100, InCombat = true },
            new SniffEvent { TimeMs = healsAt, Type = SniffEventType.SpellCast, Guid = boss, Entry = 8, HealthPct = 100, InCombat = true, Targets = [boss] },
            new SniffEvent { TimeMs = 9000, Type = SniffEventType.FactionChanged, Guid = boss, Entry = 8, HealthPct = 100 }
        ];
        Assert.That(SceneTrigger.Find(events, boss, new HashSet<string>(), 9000)?.HealthPct, Is.EqualTo(healthPct));
    }

    [Test]
    public void TheHealthOfTheSameMomentIsTheOneOfTheEvent()
    {
        const string boss = "boss";
        List<SniffEvent> events =
        [
            new SniffEvent { TimeMs = 1000, Type = SniffEventType.CombatEnter, Guid = boss },
            new SniffEvent { TimeMs = 5000, Type = SniffEventType.SpellCastStart, Guid = boss, Entry = 8, HealthPct = 10 },
            new SniffEvent { TimeMs = 5000, Type = SniffEventType.UnitFlagsChanged, Guid = boss, Entry = 8, Id = 256, OldValue = 0 }
        ];
        Assert.That(SceneTrigger.Find(events, boss, new HashSet<string>(), 5000)!.HealthPct, Is.EqualTo(10));
    }

    [TestCase(true, 0f, SceneTriggerKind.LowHealth, Description = "it seems to die")]
    [TestCase(true, 80f, SceneTriggerKind.UseItem)]
    [TestCase(false, 0f, SceneTriggerKind.UseItem)]
    public void TheLastHitOfAFightIsNoTrigger(bool fights, float health, SceneTriggerKind kind)
    {
        const string boss = "boss";
        List<SniffEvent> events =
        [
            new SniffEvent { TimeMs = 5000, Type = SniffEventType.SpellCast, ObjectType = UniversalHighGuid.Player, Guid = "player", Spell = 9, Target = boss },
            new SniffEvent { TimeMs = 5300, Type = SniffEventType.NpcFlagsChanged, Guid = boss, Entry = 8 },
            new SniffEvent { TimeMs = 6400, Type = SniffEventType.SpellCast, Guid = boss, Entry = 8, HealthPct = health }
        ];
        if (fights)
            events.Insert(0, new SniffEvent { TimeMs = 1000, Type = SniffEventType.CombatEnter, Guid = boss });
        Assert.That(SceneTrigger.Find(events, boss, new HashSet<string>(), 5300)!.Kind, Is.EqualTo(kind));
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

    /// <summary>A gong casts a spell on the sleeping one.</summary>
    [TestCase("sleeper", SceneTriggerKind.UseItem)]
    [TestCase("somebody", SceneTriggerKind.UseGameObject)]
    public void TheSpellOfTheObjectHitsTheActor(string hit, SceneTriggerKind kind)
    {
        List<SniffEvent> events =
        [
            new SniffEvent { Packet = 1, TimeMs = 1000, Type = SniffEventType.PlayerUseGameobject, Guid = "gong", Entry = 9, ObjectType = UniversalHighGuid.GameObject },
            new SniffEvent { Packet = 2, TimeMs = 1100, Type = SniffEventType.SpellCast, Guid = "player", ObjectType = UniversalHighGuid.Player, Spell = 104012, Targets = [hit, "gong"] },
            new SniffEvent { Packet = 3, TimeMs = 1300, Type = SniffEventType.Chat, Guid = "sleeper", Text = "Snort" }
        ];
        var trigger = SceneTrigger.Find(events, "sleeper", new HashSet<string>(), 1300)!;
        Assert.That((trigger.Kind, trigger.HitsMainActor), Is.EqualTo((kind, hit == "sleeper")));
    }

    /// <summary>The rocket which the player shoots from a balloon.</summary>
    [TestCase("balloon", true)]
    [TestCase("survivor", false, Description = "it only casts on itself")]
    public void TheVehicleOfThePlayerHitsTheActor(string caster, bool starts)
    {
        List<SniffEvent> events =
        [
            new SniffEvent { Packet = 1, TimeMs = 1000, Type = SniffEventType.SpellCast, Guid = caster, Entry = 9, ObjectType = UniversalHighGuid.Vehicle, Spell = 72337, Targets = ["survivor"], WhileControlled = true },
            new SniffEvent { Packet = 2, TimeMs = 1300, Type = SniffEventType.Chat, Guid = "survivor", Text = "Thanks!" }
        ];
        var trigger = SceneTrigger.Find(events, "survivor", new HashSet<string>(), 1300);
        Assert.That(trigger is { HitsMainActor: true, Id: 72337 }, Is.EqualTo(starts));
        Assert.That(trigger?.IsPlayerTheSource(38571) == true, Is.False, "the script gets the balloon");
    }

    /// <summary>The client is told about the creature after its first line.</summary>
    [TestCase(250, SceneTriggerKind.Spawn)]
    [TestCase(900, SceneTriggerKind.AreaTrigger)]
    public void TheSpawnCanComeAfterTheLine(int lateMs, SceneTriggerKind kind)
    {
        List<SniffEvent> events =
        [
            new SniffEvent { TimeMs = 1000, Type = SniffEventType.PlayerEnterAreatrigger, Id = 5030 },
            new SniffEvent { TimeMs = 1300, Type = SniffEventType.Chat, Guid = "a", Text = "My treasure!" },
            new SniffEvent { TimeMs = 1300 + lateMs, Type = SniffEventType.Spawn, Guid = "a", Entry = 7 }
        ];
        Assert.That(SceneTrigger.Find(events, "a", new HashSet<string> { "a" }, 1300)!.Kind, Is.EqualTo(kind));
    }

    /// <summary>A shot of the player makes it kill itself.</summary>
    [TestCase(100, SceneTriggerKind.UseItem)]
    [TestCase(0, SceneTriggerKind.Death, Description = "the shot killed it, and the spell is of its death")]
    public void WhoKillsItselfAnswersTheHit(float health, SceneTriggerKind kind)
    {
        SniffEvent[] events =
        [
            new() { Packet = 1, TimeMs = 1000, Type = SniffEventType.SpellCast, Guid = "cannon", ObjectType = UniversalHighGuid.Vehicle, ByPlayer = true, Spell = 72207, Target = "a" },
            new() { Packet = 2, TimeMs = 1000, Type = SniffEventType.SpellCast, Guid = "a", Entry = 7, ObjectType = UniversalHighGuid.Creature, Spell = 45254, Target = "a", HealthPct = health },
            new() { Packet = 3, TimeMs = 1000, Type = SniffEventType.Death, Guid = "a", Entry = 7, ObjectType = UniversalHighGuid.Creature },
            new() { Packet = 3, TimeMs = 1000, Type = SniffEventType.Death, Guid = "other", Entry = 7, ObjectType = UniversalHighGuid.Creature }
        ];
        Assert.That(SceneTrigger.Find(events, "a", new HashSet<string> { "a" }, 1000)!.Kind, Is.EqualTo(kind));
    }

    [TestCase(1175, SceneTriggerKind.Death)]
    [TestCase(500, SceneTriggerKind.QuestReward, Description = "the line comes long after the death")]
    public void TheLastWordsComeFromTheDeath(int deathMs, SceneTriggerKind kind)
    {
        List<SniffEvent> events =
        [
            new SniffEvent { TimeMs = 400, Type = SniffEventType.QuestReward, Quest = 11 },
            new SniffEvent { TimeMs = deathMs, Type = SniffEventType.Death, Guid = "a", Entry = 7 },
            new SniffEvent { TimeMs = 1300, Type = SniffEventType.Chat, Guid = "a", Text = "I have fallen!" }
        ];
        Assert.That(SceneTrigger.Find(events, "a", new HashSet<string> { "a" }, 1300)!.Kind, Is.EqualTo(kind));
    }

    /// <summary>It casts a shield again and again, also right before the player blows the horn.</summary>
    [TestCase(false, true)]
    [TestCase(true, false, Description = "it speaks before the hit")]
    public void TheHitCanComeAfterAnotherStep(bool speaksBefore, bool isHit)
    {
        const uint horn = 56189;
        List<SniffEvent> events =
        [
            new SniffEvent { TimeMs = 1000, Type = SniffEventType.PlayerUseItem, Spell = horn },
            new SniffEvent { TimeMs = 1300, Type = SniffEventType.SpellCast, Guid = "a", Spell = 56221, ObjectType = UniversalHighGuid.Creature },
            new SniffEvent { TimeMs = 2200, Type = SniffEventType.SpellCast, Guid = "p", Spell = horn, ObjectType = UniversalHighGuid.Player, Targets = ["a"] }
        ];
        if (speaksBefore)
            events.Insert(2, new SniffEvent { TimeMs = 1500, Type = SniffEventType.Chat, Guid = "a", Text = "Who goes there?" });
        Assert.That(SceneTrigger.Find(events, "a", new HashSet<string> { "a" }, 1300)!.HitsMainActor, Is.EqualTo(isHit));
    }

    /// <summary>The one with the gossip begins the scene, and brings the speaker.</summary>
    [Test]
    public void TheGossipOfAnotherActorIsBeforeALateSpawn()
    {
        List<SniffEvent> events =
        [
            new SniffEvent { TimeMs = 1000, Type = SniffEventType.GossipSelect, Id = 12459, Guid = "driver", Entry = 8, ObjectType = UniversalHighGuid.Creature },
            new SniffEvent { TimeMs = 1300, Type = SniffEventType.Chat, Guid = "a", Text = "Ready?" },
            new SniffEvent { TimeMs = 1400, Type = SniffEventType.Spawn, Guid = "a", Entry = 7 }
        ];
        Assert.That(SceneTrigger.Find(events, "a", new HashSet<string> { "a", "driver" }, 1300)!.Entry, Is.EqualTo(8));
    }

    [TestCase("a", 101u, true)]
    [TestCase("another", 101u, false, Description = "nobody else gets the event")]
    [TestCase("a", 456u, false, Description = "the client does it when the map opens")]
    public void ATextEmoteAtTheActorStartsTheScene(string target, uint emote, bool starts)
    {
        List<SniffEvent> events =
        [
            new SniffEvent { TimeMs = 1000, Type = SniffEventType.PlayerTextEmote, Id = emote, Guid = target, Entry = 7, ObjectType = UniversalHighGuid.Creature },
            new SniffEvent { TimeMs = 1300, Type = SniffEventType.Chat, Guid = "a", Text = "Hello!" }
        ];
        var trigger = SceneTrigger.Find(events, "a", new HashSet<string> { "a" }, 1300);
        Assert.That(trigger is { Kind: SceneTriggerKind.TextEmote, Id: 101, Entry: 7 }, Is.EqualTo(starts));
        Assert.That(trigger == null, Is.EqualTo(!starts));
    }

    /// <summary>The player shoots until the enemy is dead, and only then the friend of the enemy speaks.</summary>
    [TestCase(2000, 5000, SceneTriggerKind.Death)]
    [TestCase(4900, 5000, SceneTriggerKind.UseItem, Description = "both at once: the player did it")]
    [TestCase(2000, 3000, SceneTriggerKind.UseItem, Description = "the death is too long ago")]
    public void TheDeathOfAnotherStartsTheScene(long usedAt, long diesAt, SceneTriggerKind kind)
    {
        List<SniffEvent> events =
        [
            new SniffEvent { TimeMs = usedAt, Type = SniffEventType.PlayerUseItem, Spell = 100 },
            new SniffEvent { TimeMs = diesAt, Type = SniffEventType.Death, Guid = "enemy", Entry = 9, ObjectType = UniversalHighGuid.Creature }
        ];
        Assert.That(SceneTrigger.Find(events, "friend", new HashSet<string> { "friend" }, 5200)!.Kind, Is.EqualTo(kind));
    }

    [TestCase(1, 0)]
    [TestCase(5, 0)]
    [TestCase(6, 5, Description = "they die all the time")]
    public void OtherDeathsMakeADeathACoincidence(int deaths, int others)
    {
        var events = Enumerable.Range(1, deaths).Select(i => new SniffEvent { TimeMs = i * 60000, Type = SniffEventType.Death, Guid = $"enemy{i}", Entry = 9, ObjectType = UniversalHighGuid.Creature }).ToList();
        Assert.That(SceneTrigger.Find(events, "friend", new HashSet<string> { "friend" }, 60200)!.CountOtherDeaths(events), Is.EqualTo(others));
    }

    /// <summary>The player asks somebody for a fight, wins it, and the prisoner next to it cheers at once and speaks later.</summary>
    [TestCase(9u, SceneTriggerKind.Death)]
    [TestCase(8u, SceneTriggerKind.GossipSelect, Description = "the player talked to somebody else")]
    public void TheDeathOfWhomThePlayerTalkedToStartsTheScene(uint talkedTo, SceneTriggerKind kind)
    {
        List<SniffEvent> events =
        [
            new SniffEvent { TimeMs = 1000, Type = SniffEventType.GossipSelect, Id = 9874, Guid = "npc", Entry = talkedTo, Text = "Fight me", ObjectType = UniversalHighGuid.Creature },
            new SniffEvent { TimeMs = 2500, Type = SniffEventType.Death, Guid = "npc2", Entry = 9, ObjectType = UniversalHighGuid.Creature }
        ];
        SceneTrigger? At(long time) => SceneTrigger.Find(events, "prisoner", new HashSet<string> { "prisoner" }, time);
        Assert.That(At(5500)!.Kind, Is.EqualTo(SceneTriggerKind.GossipSelect));
        Assert.That(SceneTrigger.Closer(At(5500), At(2503), 5)!.Kind, Is.EqualTo(kind));
    }

    /// <summary>Enemies die around it all the time, but the player clicked on the actor itself.</summary>
    [TestCase("construct", SceneTriggerKind.SpellClick)]
    [TestCase("other", SceneTriggerKind.Death)]
    public void AClickOnTheActorIsNearerThanADeath(string clicked, SceneTriggerKind kind)
    {
        List<SniffEvent> events =
        [
            new SniffEvent { TimeMs = 2000, Type = SniffEventType.PlayerSpellClick, Guid = clicked, Entry = 5, ObjectType = UniversalHighGuid.Creature },
            new SniffEvent { TimeMs = 2800, Type = SniffEventType.Death, Guid = "enemy", Entry = 9, ObjectType = UniversalHighGuid.Creature }
        ];
        Assert.That(SceneTrigger.Find(events, "construct", new HashSet<string> { "construct" }, 3000)!.Kind, Is.EqualTo(kind));
    }

    /// <summary>The player uses an object of another quest, and a bandage on the wounded one after that: it gets up at once and speaks later.</summary>
    [Test]
    public void AHitOnTheActorIsNearerThanAnObject()
    {
        const uint bandage = 80987;
        List<SniffEvent> events =
        [
            new SniffEvent { TimeMs = 1000, Type = SniffEventType.PlayerUseGameobject, Guid = "part", Entry = 205208, ObjectType = UniversalHighGuid.GameObject },
            new SniffEvent { TimeMs = 3000, Type = SniffEventType.SpellCast, Guid = "player", ObjectType = UniversalHighGuid.Player, Spell = bandage, Targets = ["wounded"] }
        ];
        SceneTrigger At(long time) => SceneTrigger.Find(events, "wounded", new HashSet<string> { "wounded" }, time)!;
        Assert.That((At(3000).HitsMainActor, At(3000).Id), Is.EqualTo((true, bandage)));
        Assert.That(At(5700).Kind, Is.EqualTo(SceneTriggerKind.UseGameObject), "of the first line alone");
        Assert.That(SceneTrigger.Closer(At(5700), At(3000), 43229)!.Id, Is.EqualTo(bandage));
    }

    [TestCase(false, SceneTriggerKind.UseItem)]
    [TestCase(true, SceneTriggerKind.UseGameObject, Description = "it did something for the item already")]
    public void TheActorTakesItsTimeToAnswer(bool answersBefore, SceneTriggerKind kind)
    {
        const uint bandage = 80987;
        List<SniffEvent> events =
        [
            new SniffEvent { TimeMs = 1000, Type = SniffEventType.PlayerUseItem, Spell = bandage },
            new SniffEvent { TimeMs = 2000, Type = SniffEventType.SpellCast, Guid = "player", ObjectType = UniversalHighGuid.Player, Spell = bandage, Targets = ["wounded"] }
        ];
        if (answersBefore)
            events.Add(new SniffEvent { TimeMs = 2500, Type = SniffEventType.Emote, Id = 1, Guid = "wounded", Entry = 43229, ObjectType = UniversalHighGuid.Creature });
        events.Add(new SniffEvent { TimeMs = 4000, Type = SniffEventType.PlayerUseGameobject, Guid = "part", Entry = 205208, ObjectType = UniversalHighGuid.GameObject });
        Assert.That(SceneTrigger.Find(events, "wounded", new HashSet<string> { "wounded" }, 5000)!.Kind, Is.EqualTo(kind));
    }

    /// <summary>The spell of the player hits one actor after another, each reacts to its own hit.</summary>
    [Test]
    public void TheItemWasUsedOnSomebodyElseOnceMore()
    {
        const uint spell = 45504;
        List<SniffEvent> events =
        [
            new SniffEvent { TimeMs = 1000, Type = SniffEventType.SpellCast, Guid = "player", ObjectType = UniversalHighGuid.Player, Spell = spell, Targets = ["a"] },
            new SniffEvent { TimeMs = 2000, Type = SniffEventType.PlayerUseItem, Spell = spell },
            new SniffEvent { TimeMs = 2000, Type = SniffEventType.SpellCast, Guid = "player", ObjectType = UniversalHighGuid.Player, Spell = spell, Targets = ["b"] }
        ];
        var trigger = SceneTrigger.Find(events, "a", new HashSet<string> { "a", "b" }, 3100)!;
        Assert.That((trigger.Kind, trigger.HitsMainActor, trigger.TimeMs), Is.EqualTo((SceneTriggerKind.UseItem, true, 1000)));
    }

    /// <summary>When the channel is broken off, nothing comes.</summary>
    [TestCase(4000, 52390u)]
    [TestCase(3000, 52389u, Description = "the other spell has nothing to do with the channel")]
    public void TheEndOfTheChannelStartsIt(long channelEnds, uint starts)
    {
        const uint channel = 52389, charm = 52390;
        List<SniffEvent> events =
        [
            new SniffEvent { TimeMs = 900, Type = SniffEventType.PlayerUseItem, Spell = channel },
            new SniffEvent { TimeMs = 1000, Type = SniffEventType.SpellCast, Guid = "player", ObjectType = UniversalHighGuid.Player, Spell = channel, Targets = ["servant"] },
            new SniffEvent { TimeMs = channelEnds, Type = SniffEventType.AuraRemoved, Guid = "servant", Spell = channel },
            new SniffEvent { TimeMs = 4000, Type = SniffEventType.SpellCast, Guid = "player", ObjectType = UniversalHighGuid.Player, Spell = charm, Targets = ["servant"] }
        ];
        var trigger = SceneTrigger.Find(events, "servant", new HashSet<string> { "servant" }, 4080)!;
        Assert.That((trigger.Kind, trigger.HitsMainActor, trigger.Id), Is.EqualTo((SceneTriggerKind.UseItem, true, starts)));
    }

    /// <summary>It stands there for a while before it says anything.</summary>
    [TestCase(1000, true)]
    [TestCase(7000, false, Description = "after the spawn")]
    public void WhatThePlayerDidBeforeASpawnIsKnown(long usedAt, bool isBefore)
    {
        List<SniffEvent> events =
        [
            new SniffEvent { TimeMs = 3000, Type = SniffEventType.Spawn, Guid = "voice", Entry = 8, ObjectType = UniversalHighGuid.Creature },
            new SniffEvent { TimeMs = 7500, Type = SniffEventType.Chat, Guid = "voice", Text = "So..." }
        ];
        events.Insert(isBefore ? 0 : 1, new SniffEvent { TimeMs = usedAt, Type = SniffEventType.PlayerUseItem, Spell = 5 });
        Assert.That(SceneTrigger.Find(events, "voice", new HashSet<string>(), 7500)!.Before?.Id, Is.EqualTo(isBefore ? 5u : (uint?)null));
    }

    [TestCase(30000, false, true)]
    [TestCase(30000, true, false, Description = "it spoke before")]
    [TestCase(60000, false, false, Description = "too long ago")]
    public void WhoSaysNothingAfterItsSpawnStartsWithIt(int silence, bool speaksBefore, bool isSpawn)
    {
        const string speaker = "speaker";
        List<SniffEvent> events = [new SniffEvent { TimeMs = 1000, Type = SniffEventType.Spawn, Guid = speaker, Entry = 8 }];
        if (speaksBefore)
            events.Add(new SniffEvent { TimeMs = 3000, Type = SniffEventType.Chat, Guid = speaker, Entry = 8, Text = "Hm." });
        events.Add(new SniffEvent { TimeMs = 1000 + silence, Type = SniffEventType.Chat, Guid = speaker, Entry = 8, Text = "At last!" });
        Assert.That(SceneTrigger.Find(events, speaker, new HashSet<string> { speaker }, 1000 + silence)?.Kind, Is.EqualTo(isSpawn ? SceneTriggerKind.Spawn : (SceneTriggerKind?)null));
    }

    [TestCase(true, SceneTriggerKind.Death)]
    [TestCase(false, SceneTriggerKind.Spawn, Description = "enemies die all the time")]
    public void WhoTurnsToADeadOneSpeaksAboutIt(bool turns, SceneTriggerKind kind)
    {
        const string observer = "observer", king = "king";
        List<SniffEvent> events =
        [
            new SniffEvent { TimeMs = 1000, Type = SniffEventType.Spawn, Guid = observer, Entry = 8 },
            new SniffEvent { TimeMs = 25000, Type = SniffEventType.Death, Guid = king, Entry = 9, ObjectType = UniversalHighGuid.Creature }
        ];
        if (turns)
            events.Add(new SniffEvent { TimeMs = 25300, Type = SniffEventType.Turn, Guid = observer, Entry = 8, Target = king });
        events.Add(new SniffEvent { TimeMs = 27600, Type = SniffEventType.Chat, Guid = observer, Entry = 8, Text = "How unfortunate." });
        Assert.That(SceneTrigger.Find(events, observer, new HashSet<string> { observer }, 27600)!.Kind, Is.EqualTo(kind));
    }

    [TestCase(SceneTriggerKind.AreaTrigger, 1003, true, true)]
    [TestCase(SceneTriggerKind.AreaTrigger, 1003, false, false, Description = "it does something else")]
    [TestCase(SceneTriggerKind.AreaTrigger, 2000, true, false)]
    [TestCase(SceneTriggerKind.UseItem, 1003, true, false, Description = "items are used all the time")]
    public void WhatHappensToThePlayerInTheAreaTriggerBelongsToIt(SceneTriggerKind kind, long time, bool onPlayer, bool expected)
    {
        const long sceneStart = 900;
        var trigger = new SceneTrigger { Kind = kind, Id = 6470, TimeMs = 1000, Description = "" };
        SceneStep cast = new() { Kind = SceneStepKind.Cast, Entry = 47874, Id = 89976, Time = time - sceneStart, TargetsPlayer = onPlayer };
        Assert.That(trigger.IsAnsweredAtOnce([cast], sceneStart), Is.EqualTo(expected));
    }

    /// <summary>The quest giver still answers when the player uses the item of the quest on somebody else.</summary>
    [TestCase("other", SceneTriggerKind.QuestAccept)]
    [TestCase("giver", SceneTriggerKind.UseItem)]
    [TestCase(null, SceneTriggerKind.UseItem)]
    public void AnItemForSomebodyElseIsNoStart(string? target, SceneTriggerKind expected)
    {
        const uint compound = 80413;
        SniffEvent[] events =
        [
            new SniffEvent { TimeMs = 1000, Type = SniffEventType.QuestAccept, Guid = "giver", Entry = 42574, Quest = 26411 },
            new SniffEvent { TimeMs = 2900, Type = SniffEventType.PlayerUseItem, Spell = compound },
            new SniffEvent { TimeMs = 2900, Type = SniffEventType.SpellCastStart, ObjectType = UniversalHighGuid.Player, Guid = "player", Spell = compound, Target = target },
            new SniffEvent { TimeMs = 4400, Type = SniffEventType.Chat, Guid = "giver", Text = "Eureka!" }
        ];
        Assert.That(SceneTrigger.Find(events, "giver", new HashSet<string> { "giver" }, 4400)?.Kind, Is.EqualTo(expected));
    }
}
