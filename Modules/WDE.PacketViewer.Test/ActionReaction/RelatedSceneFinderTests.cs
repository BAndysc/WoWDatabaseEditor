using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using WDE.PacketViewer.Mcp.SniffEvents;
using WDE.PacketViewer.Processing.Processors.ActionReaction;

namespace WDE.PacketViewer.Test.ActionReaction;

public class RelatedSceneFinderTests
{
    private const string Player = "player";

    private readonly List<SniffEvent> events = new();
    private readonly List<SniffObjectInfo> objects = new();

    [SetUp]
    public void Clear()
    {
        events.Clear();
        objects.Clear();
    }

    /// <summary>The packet number is the position; an object is known from its first event (a creature at 0,0).</summary>
    private int Add(long time, string type, string? guid, string? text = null, string? target = null, uint? spell = null, int? emote = null,
        float[]? at = null, uint? duration = null, params string[] hits)
    {
        if (guid != null && guid != Player)
            Object(guid);
        events.Add(new SniffEvent
        {
            Packet = events.Count + 1, TimeMs = time, Type = type, Guid = guid, Entry = guid == null || guid == Player ? null : (uint)guid[0], Text = text,
            Target = target, Spell = spell, Emote = emote, Position = at, DurationMs = duration, Targets = hits.Length > 0 ? hits.ToList() : null
        });
        return events.Count;
    }

    private SniffObjectInfo Object(string guid, float x = 0)
    {
        var info = objects.FirstOrDefault(o => o.Guid == guid);
        if (info == null)
            objects.Add(info = new SniffObjectInfo { Guid = guid, ObjectType = "Creature", Entry = guid[0], FirstPosition = new[] { x, 0, 0 } });
        return info;
    }

    private SniffObjectInfo Summon(string guid, bool byPlayer = true)
    {
        var info = Object(guid);
        info.Spawned = true;
        info.SummonedBy = byPlayer ? Player : null;
        info.SummonedByPlayer = byPlayer;
        info.CreatedBySpell = 1;
        return info;
    }

    private RelatedScene? Find(int packet, out RelatedSceneFailure failure, string? actor = null) =>
        new RelatedSceneFinder(events, objects, Player).Find(packet, events.FirstOrDefault(e => e.Packet == packet)?.TimeMs ?? 0, actor, out failure);

    private RelatedScene Find(int packet)
    {
        var scene = Find(packet, out var failure);
        Assert.That(failure, Is.EqualTo(RelatedSceneFailure.None), $"from packet {packet}");
        return scene!;
    }

    private static string Describe(RelatedScene scene) => $"{scene.FromPacket}-{scene.ToPacket}: {string.Join(",", scene.Actors.Order())}";

    // the old finder went back along the most probable reasons, however far, and took only what followed the last one:
    // a line in the middle gave one packet of somebody else
    [Test]
    public void EveryPacketOfASceneGivesTheSameScene()
    {
        Add(0, "emote", "far away", emote: 1);
        int accept = Add(50000, "quest_accept", "giver");
        Add(50100, "npc_flags_changed", "giver");
        Add(51000, "chat", "giver", "Come out and face me!");
        Object("general", 20);
        Add(62000, "move", "general", at: new float[] { 10, 0, 0 }, duration: 2000);
        Add(66000, "chat", "general", "You dare?");
        Add(70000, "anim_kit_oneshot", "general");
        Add(75000, "chat", "giver", "For my son!", target: Player);
        int last = Add(80000, "despawn", "general");
        Add(200000, "emote", "far away", emote: 1);

        for (int packet = accept; packet <= last; ++packet)
            Assert.That(Describe(Find(packet)), Is.EqualTo($"{accept}-{last}: general,giver"), $"from packet {packet}");
    }

    // the old finder returned the first packet of the sniff as the "scene"
    [Test]
    public void PacketWhichTellsNothing()
    {
        Add(1000, "chat", "a", "Hello");
        Add(2000, "chat", "b", "Hi");
        Assert.That(Find(77, out var failure), Is.Null);
        Assert.That(failure, Is.EqualTo(RelatedSceneFailure.NothingToStartFrom));
        // the same packet when the list knows whose it is, e.g. a melee hit
        events[1].TimeMs = 1500;
        var scene = new RelatedSceneFinder(events, objects, Player).Find(77, 1200, "a", out failure)!;
        Assert.That(scene.Actors, Is.EquivalentTo(new[] { "a", "b" }));
        Assert.That(scene.Packets, Does.Contain(77));
    }

    [Test]
    public void NothingHappensAroundIt()
    {
        int alone = Add(1000, "chat", "a", "Nobody listens");
        int accept = Add(90000, "quest_accept", "b");
        Add(200000, "chat", "a", "Still nobody");
        Assert.That(Find(alone, out var failure), Is.Null);
        Assert.That(failure, Is.EqualTo(RelatedSceneFailure.NothingAround));
        Assert.That(Find(accept, out failure), Is.Null);
        Assert.That(failure, Is.EqualTo(RelatedSceneFailure.NothingFollows));
    }

    // the old finder took the player as an actor: every packet of its movement was shown
    [Test]
    public void ThePlayerIsNoActorButWhatItDoesInTheSceneIsKept()
    {
        Add(500, "spell_cast", Player, spell: 5, hits: "wolf");
        int accept = Add(1000, "quest_accept", "giver");
        int buff = Add(1500, "spell_cast", "giver", spell: 10, target: Player);
        int aura = Add(1500, "aura_applied", Player, spell: 10, target: "giver");
        int ownAura = Add(2000, "aura_applied", Player, spell: 99);
        int help = Add(3000, "spell_cast", Player, spell: 20, hits: "giver");
        int fight = Add(4000, "spell_cast", Player, spell: 5, hits: "wolf");
        int phase = Add(5000, "phase_shift", null);
        int credit = Add(5500, "quest_objectives_complete", null);
        int thanks = Add(6000, "chat", "giver", "Thanks");
        Add(6500, "phase_shift", null);

        var scene = Find(buff);
        Assert.That(scene.Actors, Is.EquivalentTo(new[] { "giver" }));
        Assert.That(scene.Packets, Is.EquivalentTo(new[] { buff, aura, help, phase, credit }));
        Assert.That(scene.Packets, Has.None.EqualTo(ownAura).And.None.EqualTo(fight));
        Assert.That((scene.FromPacket, scene.ToPacket), Is.EqualTo((accept, thanks)));
    }

    // the old finder ended at the last line and began with what somebody near did before
    [Test]
    public void SummonsOfAnActionAndTheirWholeLife()
    {
        Object("flag", 5);
        int click = Add(10000, "player_spell_click", "flag");
        Summon("driver");
        Summon("wyvern");
        Add(10300, "spawn", "driver", at: new float[] { 5, 0, 0 });
        Add(10300, "spawn", "wyvern", at: new float[] { 5, 0, 0 });
        Add(10400, "vehicle_enter", Player, target: "wyvern");
        Add(12000, "chat", "driver", "Hold on tight");
        // nobody says anything for a minute and a half of the flight
        int line = Add(100000, "chat", "driver", "Here we are");
        int exit = Add(130000, "vehicle_exit", Player, target: "wyvern");
        Add(131000, "despawn", "driver");
        int end = Add(131000, "despawn", "wyvern");
        Add(160000, "chat", "bystander", "Fresh meat");

        foreach (var packet in new[] { click, line, end })
        {
            var scene = Find(packet);
            Assert.That(Describe(scene), Is.EqualTo($"{click}-{end}: driver,flag,wyvern"), $"from packet {packet}");
            Assert.That(scene.Packets, Does.Contain(exit));
        }
        Assert.That(Find(line).TriggerPacket, Is.EqualTo(click));
    }

    [Test]
    public void WhatCreaturesAlwaysDoKeepsNoSceneOpen()
    {
        // a smith who hammers, a guard on its round and a totem which pulses, all next to the quest giver
        for (int i = 0; i < 30; ++i)
        {
            Add(i * 4000, "emote", "giver", emote: 233);
            Add(i * 4000 + 100, "spell_cast", "totem", spell: 7, hits: "giver");
            Add(i * 4000 + 200, "move", "guard", at: new float[] { i % 2 * 30, 0, 0 }, duration: 3500);
            Add(i * 4000 + 300, "move_random", "sheep", at: new float[] { 3, 0, 0 });
            if (i == 10)
            {
                Add(40500, "quest_accept", "giver");
                Add(41000, "chat", "giver", "Be careful out there");
                Add(42000, "emote", "giver", emote: 2);
            }
        }
        var bow = events.Single(e => e.Emote == 2);
        var scene = Find(bow.Packet);
        Assert.That(scene.Actors, Is.EquivalentTo(new[] { "giver" }));
        Assert.That((scene.FromPacket, scene.ToPacket), Is.EqualTo((bow.Packet - 2, bow.Packet)));
    }

    [Test]
    public void ALongPauseBetweenTwoLinesIsStillOneTalk()
    {
        int first = Add(1000, "chat", "a", "Look at the sky");
        int second = Add(46000, "chat", "a", "Did you see the bomber?");
        Assert.That(Describe(Find(first)), Is.EqualTo(Describe(Find(second))));
        Assert.That(Find(first).ToPacket, Is.EqualTo(second));

        // not something else it does that much later
        events.Clear();
        first = Add(1000, "chat", "a", "Look at the sky");
        Add(2000, "emote", "a", emote: 1);
        Add(46000, "emote", "a", emote: 2);
        Assert.That(Find(first).ToPacket, Is.EqualTo(first + 1));

        // and not what it says all the time
        events.Clear();
        for (int i = 0; i < 6; ++i)
            Add(i * 40000, "chat", "a", "Fresh bread!");
        Assert.That(Find(3, out var failure), Is.Null);
        Assert.That(failure, Is.EqualTo(RelatedSceneFailure.NothingAround));
    }

    [Test]
    public void WhoAnActorFightsIsShownButItsOtherFightsAreNot()
    {
        int accept = Add(1000, "quest_accept", "chief");
        Add(2000, "chat", "chief", "Die, traitor!");
        Add(3000, "combat_enter", "chief");
        int hit = Add(4000, "spell_cast", "chief", spell: 3, hits: "guard");
        Add(9000, "combat_exit", "chief");
        int end = Add(10000, "chat", "chief", "It is done");
        // the guard goes on with somebody else
        Add(12000, "combat_enter", "guard");
        Add(15000, "spell_cast", "guard", spell: 4, hits: "wolf");
        Add(30000, "spell_cast", "guard", spell: 4, hits: "wolf");
        Add(45000, "combat_exit", "guard");

        foreach (var packet in new[] { accept, hit, end })
            Assert.That(Describe(Find(packet)), Is.EqualTo($"{accept}-{end}: chief,guard"), $"from packet {packet}");
    }

    [Test]
    public void WhoSpeaksNextToTheSceneJoinsButNotFarAwayOrInAFight()
    {
        int first = Add(1000, "chat", "a", "Is it true?");
        Object("b", 10);
        Add(8000, "chat", "b", "It is");
        Object("far", 500);
        Add(9000, "chat", "far", "Fish! Fresh fish!");
        Object("wolf", 5);
        Add(9500, "combat_enter", "wolf");
        Add(10000, "chat", "wolf", "%s howls.");
        // what the player summoned follows it everywhere
        Summon("pet");
        Add(11000, "chat", "pet", "I am hungry");
        Assert.That(Find(first).Actors, Is.EquivalentTo(new[] { "a", "b" }));
    }

    [Test]
    public void TheActionOfThePlayerRightBeforeIsTheStart()
    {
        int item = Add(1000, "player_use_item", null, spell: 50);
        int cast = Add(1100, "spell_cast", Player, spell: 50, hits: "ogre");
        Add(1200, "aura_applied", "ogre", spell: 50, target: Player);
        int line = Add(3000, "chat", "ogre", "No more hurt! Me join you!");
        int faction = Add(3500, "faction_changed", "ogre");
        foreach (var packet in new[] { item, cast, line })
        {
            var scene = Find(packet);
            Assert.That(Describe(scene), Is.EqualTo($"{item}-{faction}: ogre"), $"from packet {packet}");
            Assert.That(scene.Packets, Is.SupersetOf(new[] { item, cast }));
        }
    }

    [Test]
    public void ASceneWhichNeverEndsIsCut()
    {
        // somebody who talks for half an hour while the player walks through area triggers
        for (int i = 0; i < 200; ++i)
        {
            Add(i * 10000, "chat", "a", "Line " + i);
            Add(i * 10000 + 5000, "player_enter_areatrigger", null);
        }
        int middle = events[200].Packet;
        var scene = Find(middle);
        Assert.That(scene.FromPacket, Is.InRange(middle - 2 * RelatedSceneFinder.MaxLength / 10000 - 2, middle - 2 * RelatedSceneFinder.MaxLength / 10000 + 2));
        Assert.That(scene.ToPacket, Is.InRange(middle + 2 * RelatedSceneFinder.MaxLength / 10000 - 2, middle + 2 * RelatedSceneFinder.MaxLength / 10000 + 2));
    }

    [Test]
    public void WhatTheActionOfThePlayerSpawns()
    {
        Object("giver");
        int accept = Add(1000, "quest_accept", "giver");
        Object("ghost", 10);
        int spawn = Add(2000, "spawn", "ghost", at: new float[] { 10, 0, 0 });
        int line = Add(4000, "chat", "ghost", "At last...");
        // one which comes back to life there a bit later and only stands
        Object("boar", 10);
        Add(5000, "spawn", "boar", at: new float[] { 12, 0, 0 });
        Add(5100, "move_random", "boar");
        foreach (var packet in new[] { accept, spawn, line })
            Assert.That(Describe(Find(packet)), Is.EqualTo($"{accept}-{line}: ghost,giver"), $"from packet {packet}");
    }
}
