using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using WDE.PacketViewer.Extraction.Verification;
using WDE.PacketViewer.Mcp.SniffEvents;
using WDE.PacketViewer.Processing.Processors.ActionReaction;
using WowPacketParser.Proto;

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
    private int Add(long time, SniffEventType type, string? guid, string? text = null, string? target = null, uint? spell = null, int? emote = null,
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

    private void InOrder()
    {
        var sorted = events.OrderBy(e => e.TimeMs).ToList();
        events.Clear();
        foreach (var e in sorted)
            Add(e.TimeMs, e.Type, e.Guid, e.Text, spell: e.Spell, at: e.Position);
    }

    private SniffObjectInfo Object(string guid, float x = 0)
    {
        var info = objects.FirstOrDefault(o => o.Guid == guid);
        if (info == null)
            objects.Add(info = new SniffObjectInfo { Guid = guid, ObjectType = UniversalHighGuid.Creature, Entry = guid[0], FirstPosition = new[] { x, 0, 0 } });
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
        Add(0, SniffEventType.Emote, "far away", emote: 1);
        int accept = Add(50000, SniffEventType.QuestAccept, "giver");
        Add(50100, SniffEventType.NpcFlagsChanged, "giver");
        Add(51000, SniffEventType.Chat, "giver", "Come out and face me!");
        Object("general", 20);
        Add(62000, SniffEventType.Move, "general", at: new float[] { 10, 0, 0 }, duration: 2000);
        Add(66000, SniffEventType.Chat, "general", "You dare?");
        Add(70000, SniffEventType.AnimKitOneshot, "general");
        Add(75000, SniffEventType.Chat, "giver", "For my son!", target: Player);
        int last = Add(80000, SniffEventType.Despawn, "general");
        Add(200000, SniffEventType.Emote, "far away", emote: 1);

        for (int packet = accept; packet <= last; ++packet)
            Assert.That(Describe(Find(packet)), Is.EqualTo($"{accept}-{last}: general,giver"), $"from packet {packet}");
    }

    [TestCase(Player, true)]
    [TestCase("rogue", false)]
    public void TheSummonsOfOtherPlayersAreNotOfTheScene(string summoner, bool isActor)
    {
        int accept = Add(1000, SniffEventType.QuestAccept, "giver");
        Add(1500, SniffEventType.Chat, "giver", "Go!");
        Summon("soul").SummonedBy = summoner;
        Add(2000, SniffEventType.Spawn, "soul", at: [1, 0, 0]);
        Assert.That(Find(accept).Actors.Contains("soul"), Is.EqualTo(isActor));
    }

    /// <summary>The bundle which the player puts down calls the defenders when it goes.</summary>
    [Test]
    public void WhoComesWhenTheObjectOfThePlayerGoesIsOfTheScene()
    {
        var track = new PlayerTrack();
        track.Add(0, new ScenePosition(0, 0, 0));
        foreach (var guid in new[] { "bundle", "defender", "wolf" })
            Object(guid).Spawned = true;
        Object("bundle").ObjectType = UniversalHighGuid.GameObject;
        int cast = Add(50_000, SniffEventType.SpellCast, Player, spell: 5);
        Add(50_100, SniffEventType.Spawn, "bundle", at: [2, 0, 0]);
        Add(54_000, SniffEventType.Spawn, "wolf", at: [5, 0, 0]);
        int gone = Add(60_200, SniffEventType.Despawn, "bundle");
        int came = Add(60_200, SniffEventType.Spawn, "defender", at: [10, 0, 0]);
        Add(65_000, SniffEventType.Chat, "defender", "Hold the line!");
        foreach (var packet in new[] { cast, gone, came })
        {
            var scene = new RelatedSceneFinder(events, objects, Player, track).Find(packet, events[packet - 1].TimeMs, null, out _)!;
            Assert.That(scene.Actors, Is.EquivalentTo(new[] { "bundle", "defender" }), $"from packet {packet}");
        }
    }

    // the old finder returned the first packet of the sniff as the "scene"
    [Test]
    public void PacketWhichTellsNothing()
    {
        Add(1000, SniffEventType.Chat, "a", "Hello");
        Add(2000, SniffEventType.Chat, "b", "Hi");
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
        int alone = Add(1000, SniffEventType.Chat, "a", "Nobody listens");
        int accept = Add(90000, SniffEventType.QuestAccept, "b");
        Add(200000, SniffEventType.Chat, "a", "Still nobody");
        Assert.That(Find(alone, out var failure), Is.Null);
        Assert.That(failure, Is.EqualTo(RelatedSceneFailure.NothingAround));
        Assert.That(Find(accept, out failure), Is.Null);
        Assert.That(failure, Is.EqualTo(RelatedSceneFailure.NothingFollows));
    }

    // the old finder took the player as an actor: every packet of its movement was shown
    [Test]
    public void ThePlayerIsNoActorButWhatItDoesInTheSceneIsKept()
    {
        Add(500, SniffEventType.SpellCast, Player, spell: 5, hits: "wolf");
        int accept = Add(1000, SniffEventType.QuestAccept, "giver");
        int buff = Add(1500, SniffEventType.SpellCast, "giver", spell: 10, target: Player);
        int aura = Add(1500, SniffEventType.AuraApplied, Player, spell: 10, target: "giver");
        int ownAura = Add(2000, SniffEventType.AuraApplied, Player, spell: 99);
        int help = Add(3000, SniffEventType.SpellCast, Player, spell: 20, hits: "giver");
        int fight = Add(4000, SniffEventType.SpellCast, Player, spell: 5, hits: "wolf");
        int phase = Add(5000, SniffEventType.PhaseShift, null);
        int credit = Add(5500, SniffEventType.QuestObjectivesComplete, null);
        int thanks = Add(6000, SniffEventType.Chat, "giver", "Thanks");
        Add(6500, SniffEventType.PhaseShift, null);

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
        int click = Add(10000, SniffEventType.PlayerSpellClick, "flag");
        Summon("driver");
        Summon("wyvern");
        Add(10300, SniffEventType.Spawn, "driver", at: new float[] { 5, 0, 0 });
        Add(10300, SniffEventType.Spawn, "wyvern", at: new float[] { 5, 0, 0 });
        Add(10400, SniffEventType.VehicleEnter, Player, target: "wyvern");
        Add(12000, SniffEventType.Chat, "driver", "Hold on tight");
        // nobody says anything for a minute and a half of the flight
        int line = Add(100000, SniffEventType.Chat, "driver", "Here we are");
        int exit = Add(130000, SniffEventType.VehicleExit, Player, target: "wyvern");
        Add(131000, SniffEventType.Despawn, "driver");
        int end = Add(131000, SniffEventType.Despawn, "wyvern");
        Add(160000, SniffEventType.Chat, "bystander", "Fresh meat");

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
            Add(i * 4000, SniffEventType.Emote, "giver", emote: 233);
            Add(i * 4000 + 100, SniffEventType.SpellCast, "totem", spell: 7, hits: "giver");
            Add(i * 4000 + 200, SniffEventType.Move, "guard", at: new float[] { i % 2 * 30, 0, 0 }, duration: 3500);
            Add(i * 4000 + 300, SniffEventType.MoveRandom, "sheep", at: new float[] { 3, 0, 0 });
            if (i == 10)
            {
                Add(40500, SniffEventType.QuestAccept, "giver");
                Add(41000, SniffEventType.Chat, "giver", "Be careful out there");
                Add(42000, SniffEventType.Emote, "giver", emote: 2);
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
        int first = Add(1000, SniffEventType.Chat, "a", "Look at the sky");
        int second = Add(46000, SniffEventType.Chat, "a", "Did you see the bomber?");
        Assert.That(Describe(Find(first)), Is.EqualTo(Describe(Find(second))));
        Assert.That(Find(first).ToPacket, Is.EqualTo(second));

        // not something else it does that much later
        events.Clear();
        first = Add(1000, SniffEventType.Chat, "a", "Look at the sky");
        Add(2000, SniffEventType.Emote, "a", emote: 1);
        Add(46000, SniffEventType.Emote, "a", emote: 2);
        Assert.That(Find(first).ToPacket, Is.EqualTo(first + 1));

        // and not what it says all the time
        events.Clear();
        for (int i = 0; i < 6; ++i)
            Add(i * 40000, SniffEventType.Chat, "a", "Fresh bread!");
        Assert.That(Find(3, out var failure), Is.Null);
        Assert.That(failure, Is.EqualTo(RelatedSceneFailure.NothingAround));
    }

    [Test]
    public void WhoAnActorFightsIsShownButItsOtherFightsAreNot()
    {
        int accept = Add(1000, SniffEventType.QuestAccept, "chief");
        Add(2000, SniffEventType.Chat, "chief", "Die, traitor!");
        Add(3000, SniffEventType.CombatEnter, "chief");
        int hit = Add(4000, SniffEventType.SpellCast, "chief", spell: 3, hits: "guard");
        Add(9000, SniffEventType.CombatExit, "chief");
        int end = Add(10000, SniffEventType.Chat, "chief", "It is done");
        // the guard goes on with somebody else
        Add(12000, SniffEventType.CombatEnter, "guard");
        Add(15000, SniffEventType.SpellCast, "guard", spell: 4, hits: "wolf");
        Add(30000, SniffEventType.SpellCast, "guard", spell: 4, hits: "wolf");
        Add(45000, SniffEventType.CombatExit, "guard");

        foreach (var packet in new[] { accept, hit, end })
            Assert.That(Describe(Find(packet)), Is.EqualTo($"{accept}-{end}: chief,guard"), $"from packet {packet}");
    }

    [Test]
    public void WhoSpeaksNextToTheSceneJoinsButNotFarAwayOrInAFight()
    {
        int first = Add(1000, SniffEventType.Chat, "a", "Is it true?");
        Object("b", 10);
        Add(8000, SniffEventType.Chat, "b", "It is");
        Object("far", 500);
        Add(9000, SniffEventType.Chat, "far", "Fish! Fresh fish!");
        Object("wolf", 5);
        Add(9500, SniffEventType.CombatEnter, "wolf");
        Add(10000, SniffEventType.Chat, "wolf", "%s howls.");
        // what the player summoned follows it everywhere
        Summon("pet");
        Add(11000, SniffEventType.Chat, "pet", "I am hungry");
        Assert.That(Find(first).Actors, Is.EquivalentTo(new[] { "a", "b" }));
    }

    [Test]
    public void TheActionOfThePlayerRightBeforeIsTheStart()
    {
        int item = Add(1000, SniffEventType.PlayerUseItem, null, spell: 50);
        int cast = Add(1100, SniffEventType.SpellCast, Player, spell: 50, hits: "ogre");
        Add(1200, SniffEventType.AuraApplied, "ogre", spell: 50, target: Player);
        int line = Add(3000, SniffEventType.Chat, "ogre", "No more hurt! Me join you!");
        int faction = Add(3500, SniffEventType.FactionChanged, "ogre");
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
            Add(i * 10000, SniffEventType.Chat, "a", "Line " + i);
            Add(i * 10000 + 5000, SniffEventType.PlayerEnterAreatrigger, null);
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
        int accept = Add(1000, SniffEventType.QuestAccept, "giver");
        Object("ghost", 10);
        int spawn = Add(2000, SniffEventType.Spawn, "ghost", at: new float[] { 10, 0, 0 });
        int line = Add(4000, SniffEventType.Chat, "ghost", "At last...");
        // one which comes back to life there a bit later and only stands
        Object("boar", 10);
        Add(5000, SniffEventType.Spawn, "boar", at: new float[] { 12, 0, 0 });
        Add(5100, SniffEventType.MoveRandom, "boar");
        foreach (var packet in new[] { accept, spawn, line })
            Assert.That(Describe(Find(packet)), Is.EqualTo($"{accept}-{line}: ghost,giver"), $"from packet {packet}");
    }

    // "Tipsy" McManus asks for something, and an invisible creature is there until he gets it
    [TestCase(Player, true)]
    [TestCase(null, false, Description = "it speaks to others there")]
    public void WhoComesFarAwayAndTellsItToThePlayerIsOfTheAction(string? target, bool isActor)
    {
        var use = Add(1000, SniffEventType.PlayerUseItem, null, spell: 5);
        Object("dragon", 170);
        Add(1010, SniffEventType.Spawn, "dragon", at: [170, 0, 0]);
        Add(1900, SniffEventType.Chat, "dragon", "You hear wings", target);
        Assert.That(Find(use, out _)?.Actors.Contains("dragon") ?? false, Is.EqualTo(isActor));
    }

    [Test]
    public void WhoComesAndGoesWithTheLinesIsAHelper()
    {
        Object("Tipsy");
        int first = 0, last = 0;
        for (int i = 0; i < 3; ++i)
        {
            Object("helper" + i, 10).Spawned = true;
            first = Add(i * 10000 + 800, SniffEventType.Spawn, "helper" + i, at: [10, 0, 0]);
            Add(i * 10000 + 1000, SniffEventType.Chat, "Tipsy", "I need fruit " + i);
            Add(i * 10000 + 5000, SniffEventType.Chat, "Tipsy", "Good job " + i);
            last = Add(i * 10000 + 5200, SniffEventType.Despawn, "helper" + i);
        }
        // a boar comes back to life and is out of sight at some other time
        Object("boar", 10).Spawned = true;
        Add(27000, SniffEventType.Spawn, "boar", at: [10, 0, 0]);
        Add(28500, SniffEventType.Despawn, "boar");
        foreach (var packet in new[] { first, last, 2 })
            Assert.That(Find(packet).Actors, Is.EquivalentTo(new[] { "Tipsy", "helper0", "helper1", "helper2" }), $"from packet {packet}");
    }

    [Test]
    public void WhatThePlayerUsesInTheSceneIsShownButDoesNotWidenIt()
    {
        Object("Barrel", 10);
        Object("other barrel", 200);
        Add(0, SniffEventType.PlayerUseGameobject, "Barrel");
        int first = Add(100000, SniffEventType.Chat, "a", "I need a papaya");
        Add(102000, SniffEventType.PlayerUseGameobject, "Barrel");
        int toss = Add(102100, SniffEventType.SpellCast, Player, spell: 7);
        Add(103000, SniffEventType.PlayerUseGameobject, "other barrel");
        int last = Add(104000, SniffEventType.Chat, "a", "Good job");
        var scene = Find(first);
        Assert.That(Describe(scene), Is.EqualTo($"{first}-{last}: a,Barrel"));
        Assert.That(scene.Packets, Does.Contain(toss));
    }

    [Test]
    public void TheCageOfAPrisonerIsShownWhoeverOpensIt()
    {
        Object("cage", 2);
        Object("other cage", 60);
        Add(100000, SniffEventType.GameobjectState, "other cage");
        Add(100500, SniffEventType.GameobjectState, "cage");
        Add(103500, SniffEventType.Chat, "a", "Thank goodness!");
        int last = Add(105000, SniffEventType.Emote, "a", emote: 2);
        Assert.That(Find(last).Actors, Is.EquivalentTo(new[] { "a", "cage" }));
    }

    // the grunts of Overlord Krom'gar salute, as they do all the day
    [Test]
    public void WhoObeysAnOrderAtOnceIsShown()
    {
        for (int time = 0; time < 200000; time += 50000)
            foreach (var grunt in new[] { "grunt 1", "grunt 2", "grunt 3" })
                Add(time, SniffEventType.Emote, grunt, emote: 66);
        int first = Add(300000, SniffEventType.Chat, "overlord", "Grunts, ATTENTION!");
        Add(300500, SniffEventType.Emote, "one alone", emote: 1);
        foreach (var grunt in new[] { "grunt 1", "grunt 2", "grunt 3" })
            Add(302000, SniffEventType.Emote, grunt, emote: 66);
        int last = events.Count;
        Assert.That(Describe(Find(first)), Is.EqualTo($"{first}-{last}: grunt 1,grunt 2,grunt 3,overlord"));
    }

    // Vex'tul's quest makes the player cast what summons the enemies
    [Test]
    public void EnemiesSummonedByASpellOfTheQuest()
    {
        int accept = Add(1000, SniffEventType.QuestAccept, "Vex'tul");
        Add(1100, SniffEventType.SpellCast, Player, spell: 85094);
        var enemy = Object("rogue", 10);
        enemy.Spawned = true;
        enemy.CreatedBySpell = 85094;
        Add(1100, SniffEventType.Spawn, "rogue", at: [10, 0, 0]);
        Add(1100, SniffEventType.CombatEnter, "rogue");
        Add(1300, SniffEventType.Chat, "Vex'tul", "Now, brothers!");
        Assert.That(Find(accept).Actors, Is.EquivalentTo(new[] { "Vex'tul", "rogue" }));
    }

    // the fights in an arena follow each other
    [Test]
    public void AQuestWhichIsAnsweredBeginsAnotherScene()
    {
        int first = Add(1000, SniffEventType.QuestAccept, "announcer");
        Add(2000, SniffEventType.Chat, "announcer", "Welcome the first one!");
        int end = Add(10000, SniffEventType.Chat, "announcer", "What a fight!");
        int second = Add(15000, SniffEventType.QuestAccept, "announcer");
        Add(16000, SniffEventType.Chat, "announcer", "Welcome the second one!");
        int last = Add(20000, SniffEventType.Chat, "announcer", "Incredible!");
        Assert.That(Describe(Find(end)), Is.EqualTo($"{first}-{end}: announcer"));
        Assert.That(Describe(Find(last)), Is.EqualTo($"{second}-{last}: announcer"));
    }

    [Test]
    public void ACrowdNextToTheSceneIsNoneOfItButWhoWasSummonedForItIs()
    {
        for (int i = 0; i < 3; ++i)
        {
            Object("guest" + i, 20);
            Add(i * 300000 + 500, SniffEventType.Chat, "guest" + i, "Great party!");
            Object("Boss" + i, 20).Spawned = true;
            Add(i * 300000 + 1000, SniffEventType.Chat, "a", "Line " + i);
            Add(i * 300000 + 2000, SniffEventType.Chat, "Boss" + i, "You are in my way!");
        }
        Assert.That(Find(2).Actors, Is.EquivalentTo(new[] { "a", "Boss0" }));
    }

    // "I will repay you one day." says every druid which the player sets free
    [Test]
    public void WhoSaysTheSameLaterHasASceneOfItsOwn()
    {
        for (int i = 0; i < 3; ++i)
        {
            Object("druid" + i).Spawned = true;
            Add(i * 15000, SniffEventType.PlayerSpellClick, "druid" + i);
            Add(i * 15000 + 1000, SniffEventType.Chat, "druid" + i, "I will repay you one day.");
            Add(i * 15000 + 2000, SniffEventType.Move, "druid" + i, at: [i, 0, 0], duration: 1000);
        }
        Assert.That(Describe(Find(5)), Is.EqualTo("4-6: druid1"));
    }

    // "The Ginormus has fallen!"
    [Test]
    public void TheDeathWhichIsCommentedIsShown()
    {
        Add(0, SniffEventType.CombatEnter, "Ginormus");
        Add(1000, SniffEventType.CombatEnter, "wolf");
        Add(30000, SniffEventType.Death, "wolf");
        Add(90000, SniffEventType.Death, "Ginormus");
        int line = Add(90100, SniffEventType.Chat, "announcer", "The Ginormus has fallen!");
        Add(95000, SniffEventType.Chat, "announcer", "What a fight!");
        Assert.That(Find(line).Actors, Is.EquivalentTo(new[] { "announcer", "Ginormus" }));
    }

    [TestCase(20000, true)]
    [TestCase(3000, false, Description = "the boss casts it all the time, so it says nothing")]
    public void WhatAlwaysComesWithACastOfTheFightIsShown(int pause, bool isShown)
    {
        Add(0, SniffEventType.Chat, "Boss", "You will die!");
        Add(1000, SniffEventType.CombatEnter, "Boss");
        for (int time = 10000; time < 80000; time += pause)
            Add(time, SniffEventType.SpellCast, "Boss", spell: 5);
        for (int i = 0; i < 3; ++i)
        {
            Object("Add" + i, 300).Spawned = true;
            Add(10100 + i * 20000, SniffEventType.Spawn, "Add" + i, at: [300, 0, 0]);
        }
        InOrder();
        Assert.That(Find(1).Actors, Is.EquivalentTo(isShown ? new[] { "Boss", "Add0", "Add1", "Add2" } : ["Boss"]));
    }
}
