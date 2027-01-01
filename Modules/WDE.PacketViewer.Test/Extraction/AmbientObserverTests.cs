using System.Collections.Generic;
using System.Linq;
using NSubstitute;
using NUnit.Framework;
using WDE.Common.DBC;
using WDE.Common.Services;
using WDE.PacketViewer.Extraction.Combat;
using WDE.PacketViewer.Extraction.Drafts;
using WDE.PacketViewer.Extraction.Verification;
using WDE.PacketViewer.Mcp.SniffEvents;
using WDE.PacketViewer.Processing.Processors;
using WDE.PacketViewer.Processing.Processors.Utils;
using WDE.QueryGenerators.Base;
using WowPacketParser.Proto;

namespace WDE.PacketViewer.Test.Extraction;

[FixtureLifeCycle(LifeCycle.InstancePerTestCase)]
public class AmbientObserverTests
{
    private const uint Entry = 7, Butchering = 100;
    private readonly SniffEventCollector sniff = new(Substitute.For<IWaypointProcessor>(), Substitute.For<IChatEmoteSoundProcessor>(), Substitute.For<IRandomMovementDetector>(),
        Substitute.For<IDespawnDetector>(), Substitute.For<ISpellCastProcessor>(), Substitute.For<IAuraSlotTracker>(), Substitute.For<IUpdateObjectFollower>(), Substitute.For<IPlayerGuidFollower>(), Substitute.For<IUnitPositionFollower>(), Substitute.For<IMapAreaStore>());

    private void Add(SniffEventType type, long time, string guid = "a", uint? spell = null, string? text = null) => sniff.Events.Add(new SniffEvent
    {
        Type = type, TimeMs = time, Packet = sniff.Events.Count, Guid = guid, Entry = Entry, ObjectType = UniversalHighGuid.Creature, Spell = spell, Text = text
    });

    private AmbientRecord Observe() => new AmbientObserver(Substitute.For<IDbcSpellService>()).Observe([sniff], null).Single();

    [TestCase(9000, 0, Description = "the answer goes on")]
    [TestCase(60000, 1)]
    public void TheNextLineOfAnAnswerIsNoTimer(long second, int lines)
    {
        Add(SniffEventType.QuestAccept, 0);
        Add(SniffEventType.Chat, 3000, text: "Into the ring!");
        Add(SniffEventType.Chat, second, text: "Here comes the fighter!");
        Assert.That(Observe().Actions.GetValueOrDefault(AmbientKey.Lines)?.Count ?? 0, Is.EqualTo(lines));
    }

    /// <summary>At the edge of the sight a creature comes and goes.</summary>
    [TestCase(3000, 1)]
    [TestCase(9000, 0, Description = "too much of the pause was not seen")]
    [TestCase(12000, 0)]
    public void APauseCanHaveAMomentOutOfSight(int awayMs, int pauses)
    {
        Add(SniffEventType.InRange, 0);
        Add(SniffEventType.SpellCast, 5000, spell: Butchering);
        Add(SniffEventType.OutOfRange, 10_000);
        Add(SniffEventType.InRange, 10_000 + awayMs);
        Add(SniffEventType.SpellCast, 25_000, spell: Butchering);
        Assert.That(Observe().Actions[AmbientKey.Of(Butchering)].Intervals, Has.Count.EqualTo(pauses));
    }

    [TestCase(20000, 0)]
    [TestCase(60000, 1)]
    public void WhatComesWithTheFightIsOfTheFight(long fight, int casts)
    {
        Add(SniffEventType.InRange, 0);
        Add(SniffEventType.SpellCast, 20000, spell: Butchering);
        Add(SniffEventType.CombatEnter, fight);
        Assert.That(Observe().Actions.GetValueOrDefault(AmbientKey.Of(Butchering))?.Count ?? 0, Is.EqualTo(casts));
    }

    [TestCase(2400, 1)]
    [TestCase(60000, 0, Description = "it holds that for something else")]
    public void WhoDrinksTakesAMug(int kept, int found)
    {
        const uint Eat = 92, Mug = 2202;
        Add(SniffEventType.InRange, 0);
        for (int i = 1; i < 6; ++i)
        {
            Add(SniffEventType.EquipmentChanged, i * 200_000);
            sniff.Events[^1].Equipment = new EquipmentItems(Mug, 0, 0);
            Add(SniffEventType.Emote, i * 200_000);
            sniff.Events[^1].Emote = (int)Eat;
            Add(SniffEventType.EquipmentChanged, i * 200_000 + kept);
            sniff.Events[^1].Equipment = new EquipmentItems(1, 0, 0);
        }
        var seen = Observe().Actions[AmbientKey.Emotes];
        Assert.That(seen.Held.Find(seen.Emotes).Count(h => h.Items.MainHand == Mug && h.KeptMs == kept), Is.EqualTo(found));
    }

    [TestCase(0, false)]
    [TestCase(5000, true, Description = "on its own, some time later")]
    public void WhatComesWithARideIsNoTimer(int castsAfter, bool isTimer)
    {
        Add(SniffEventType.InRange, 0);
        for (int i = 1; i < 6; ++i)
        {
            Add(SniffEventType.SpellCast, i * 20000 + castsAfter, spell: Butchering);
            Add(SniffEventType.VehicleExit, i * 20000);
        }
        Assert.That(Observe().Actions.ContainsKey(AmbientKey.Of(Butchering)), Is.EqualTo(isTimer));
    }

    [Test]
    public void WhatItCastsWhileAPlayerControlsItIsNoTimer()
    {
        Add(SniffEventType.InRange, 0);
        for (int i = 1; i < 6; ++i)
        {
            Add(SniffEventType.SpellCast, i * 20000, spell: Butchering);
            sniff.Events[^1].WhileControlled = true;
        }
        Assert.That(Observe().Actions, Does.Not.ContainKey(AmbientKey.Of(Butchering)));
    }

    [TestCase(700, 1, true)]
    [TestCase(30000, 1, false)]
    [TestCase(700, 3, false, Description = "the last one of a timer")]
    public void WhatComesRightBeforeTheDespawnIsAFarewell(int despawnsAfter, int times, bool isFarewell)
    {
        for (int i = 0; i < 3; ++i)
        {
            Add(SniffEventType.InRange, i, $"c{i}");
            for (int t = 0; t < times; ++t)
                Add(SniffEventType.SpellCast, 20000 + t * 10000 + i, $"c{i}", Butchering);
        }
        for (int i = 0; i < 3; ++i)
            Add(SniffEventType.Despawn, 20000 + (times - 1) * 10000 + i + despawnsAfter, $"c{i}");
        Assert.That(Observe().Actions[AmbientKey.Of(Butchering)].IsFarewell, Is.EqualTo(isFarewell));
    }

    [TestCase(0, 0, false, true)]
    [TestCase(0, 3, false, false, Description = "others spawn and don't cast it")]
    [TestCase(4000, 0, false, false, Description = "no timer is that different")]
    [TestCase(0, 0, true, false, Description = "the first spell of the fight")]
    public void ACastAfterTheSpawnIsATimer(int laterEach, int others, bool fights, bool isTimer)
    {
        for (int i = 0; i < 3 + others; ++i)
        {
            Add(SniffEventType.Spawn, i * 20000, $"c{i}");
            if (i < 3)
                Add(SniffEventType.SpellCast, i * 20000 + 1500 + i * laterEach, $"c{i}", Butchering);
            if (fights)
                Add(SniffEventType.CombatEnter, i * 20000 + 2000, $"c{i}");
            Add(SniffEventType.Despawn, i * 20000 + 15000, $"c{i}");
        }
        var (record, key) = (Observe(), AmbientKey.Of(Butchering));
        Assert.That(record.OnceAfterSpawn(key, record.Actions[key], Substitute.For<IDbcSpellService>()) != null, Is.EqualTo(isTimer));
    }

    [TestCase(56000, 1500, true)]
    [TestCase(56000, 9000, false, Description = "too different")]
    [TestCase(1500, 100, false, Description = "that is a timer of the spawn")]
    public void ALateCastAfterEachSpawnIsAStepOfItsList(int after, int laterEach, bool isStep)
    {
        for (int i = 0; i < 3; ++i)
        {
            Add(SniffEventType.Spawn, i * 100000, $"c{i}");
            Add(SniffEventType.SpellCast, i * 100000 + after + i * laterEach, $"c{i}", Butchering);
            Add(SniffEventType.Despawn, i * 100000 + 90000, $"c{i}");
        }
        Assert.That(Observe().Actions[AmbientKey.Of(Butchering)].LateAfterSpawn != null, Is.EqualTo(isStep));
    }

    [TestCase(20, 50)]
    [TestCase(58, 70, Description = "the closest one within 50 yd would be nobody")]
    public void TheDraftLooksAsFarAsTheTargetsWere(int yards, int searches)
    {
        const string target = "b";
        Add(SniffEventType.InRange, 0);
        sniff.Events[^1].Position = [0, 0, 0];
        Add(SniffEventType.InRange, 0, target);
        sniff.Events[^1].Position = [yards, 0, 0];
        sniff.Events[^1].Entry = 9;
        sniff.Objects[new UniversalGuid { Entry = 9 }] = new SniffObjectInfo { Guid = target, Entry = 9, ObjectType = UniversalHighGuid.Creature };
        for (int i = 1; i < 6; ++i)
        {
            Add(SniffEventType.SpellCast, i * 20000, spell: Butchering);
            sniff.Events[^1].Target = target;
        }
        var seen = new AmbientObserver(Substitute.For<IDbcSpellService>()).Observe([sniff], null).Single(r => r.Actions.Count > 0).Actions[AmbientKey.Of(Butchering)];
        Assert.That(seen.TargetYards, Is.EqualTo((float)yards));
        Assert.That(new AmbientSpell(Butchering, 9, true) { TargetYards = seen.TargetYards }.SearchDistance, Is.EqualTo(searches));
    }

    [TestCase("$N has done it again!", 0)]
    [TestCase("Somebody has done it again!", 1)]
    public void ALineWithTheNameOfThePlayerIsNoTimer(string text, int lines)
    {
        Add(SniffEventType.InRange, 0);
        Add(SniffEventType.Chat, 30000, text: text);
        Assert.That(Observe().Actions.GetValueOrDefault(AmbientKey.Lines)?.Count ?? 0, Is.EqualTo(lines));
    }

    private void AddCreature(string guid, uint entry) =>
        sniff.Objects[new UniversalGuid { Entry = entry }] = new SniffObjectInfo { Guid = guid, Entry = entry, ObjectType = UniversalHighGuid.Creature };

    [TestCase(null, 1)]
    [TestCase("a player", 0, Description = "the end of a quest, each time for another one")]
    public void ALineToAPlayerIsNoTimer(string? target, int lines)
    {
        Add(SniffEventType.InRange, 0);
        Add(SniffEventType.Chat, 30000, text: "We have a new champion!");
        sniff.Events[^1].Target = target;
        Assert.That(Observe().Actions.GetValueOrDefault(AmbientKey.Lines)?.Count ?? 0, Is.EqualTo(lines));
    }

    [TestCase(SniffEventType.Spawn, true)]
    [TestCase(SniffEventType.InRange, false, Description = "nobody knows when it began")]
    public void AChannelCanBeginWithTheSpawn(SniffEventType comes, bool isAtSpawn)
    {
        var spells = Substitute.For<IDbcSpellService>();
        spells.Exists(Butchering).Returns(true);
        spells.GetSpellDuration(Butchering).Returns(System.TimeSpan.MaxValue);
        spells.GetAttributes<SpellAttr1>(Butchering).Returns(SpellAttr1.IsChannelled);
        foreach (var (guid, time) in new[] { ("a", 0), ("b", 9000) })
        {
            Add(comes, time, guid);
            sniff.Events[^1].Channels = new SniffChannelling(Butchering, 9);
        }
        Assert.That(new AmbientObserver(spells).Observe([sniff], null).Single(r => r.Entry == Entry).EndlessChannels.Single().BeginsAtSpawn, Is.EqualTo(isAtSpawn));
    }

    /// <summary>The server casts such a spell again every minute.</summary>
    [TestCase(false, 60800, true)]
    [TestCase(true, 60800, false, Description = "another spell makes it cast")]
    [TestCase(false, 9000, false, Description = "a usual timer")]
    public void ABeamIsKeptUp(bool triggered, int pause, bool isChannel)
    {
        const uint bunny = 9;
        AddCreature("bunny", bunny);
        var spells = Substitute.For<IDbcSpellService>();
        spells.Exists(Butchering).Returns(true);
        spells.GetSpellDuration(Butchering).Returns(System.TimeSpan.MaxValue);
        spells.GetAttributes<SpellAttr1>(Butchering).Returns(SpellAttr1.IsChannelled);
        Add(SniffEventType.InRange, 0);
        sniff.Events[^1].Channels = new SniffChannelling(Butchering, bunny);
        for (int i = 0; i < 2; ++i)
        {
            Add(SniffEventType.SpellCast, 5000 + i * pause, spell: Butchering);
            (sniff.Events[^1].Target, sniff.Events[^1].Triggered) = ("bunny", triggered ? true : null);
        }
        Add(SniffEventType.InRange, 200000, "b");
        var channels = new AmbientObserver(spells).Observe([sniff], null).Single(r => r.Entry == Entry).EndlessChannels;
        Assert.That(channels.Select(c => (c.Target, c.Units.Count, c.Others, c.Casts, c.Sights, c.Repeat?.Min)), Is.EqualTo(isChannel ? new[] { ((uint?)bunny, 1, 1, 2, 1, (int?)pause) } : []));
    }

    [TestCase(1, true, Description = "it chains what it has just summoned")]
    [TestCase(4000, false)]
    public void AChannelCanBeTheSecondHalfOfAStep(int afterMs, bool isStep)
    {
        const uint summon = 5;
        AddCreature("victim", 9);
        var spells = Substitute.For<IDbcSpellService>();
        spells.Exists(Arg.Any<uint>()).Returns(true);
        spells.GetSpellDuration(Butchering).Returns(System.TimeSpan.MaxValue);
        spells.GetAttributes<SpellAttr1>(Butchering).Returns(SpellAttr1.IsChannelled);
        foreach (var (guid, time) in new[] { ("a", 0), ("b", 100000) })
        {
            Add(SniffEventType.InRange, time, guid);
            Add(SniffEventType.SpellCast, time + 20000, guid, spell: summon);
            Add(SniffEventType.SpellCast, time + 20000 + afterMs, guid, spell: Butchering);
            sniff.Events[^1].Target = "victim";
        }
        Assert.That(new AmbientObserver(spells).Observe([sniff], null).Single(r => r.Entry == Entry).EndlessChannels.Single().After, Is.EqualTo(isStep ? summon : (uint?)null));
    }

    [TestCase(4000, true)]
    [TestCase(90000, false, Description = "it kept it up for long")]
    public void AChannelWithoutAnEndCanBeStopped(int afterMs, bool isStopped)
    {
        AddCreature("victim", 9);
        var spells = Substitute.For<IDbcSpellService>();
        spells.Exists(Arg.Any<uint>()).Returns(true);
        spells.GetSpellDuration(Butchering).Returns(System.TimeSpan.MaxValue);
        spells.GetAttributes<SpellAttr1>(Butchering).Returns(SpellAttr1.IsChannelled);
        foreach (var (guid, time) in new[] { ("a", 0), ("b", 200000) })
        {
            Add(SniffEventType.InRange, time, guid);
            Add(SniffEventType.SpellCast, time + 20000, guid, spell: Butchering);
            sniff.Events[^1].Target = "victim";
            Add(SniffEventType.ChannelEnd, time + 20000 + afterMs, guid, spell: Butchering);
        }
        Assert.That(new AmbientObserver(spells).Observe([sniff], null).Single(r => r.Entry == Entry).EndlessChannels.Single().IsStopped, Is.EqualTo(isStopped));
    }

    [TestCase(10, null)]
    [TestCase(30, 20f, Description = "the other one is closer")]
    public void TheTargetOfABeamCanBeFartherThanTheClosest(float yards, float? closest)
    {
        var objects = new Dictionary<string, SniffObjectInfo>
        {
            ["a"] = At("a", 1, 0), ["target"] = At("target", 9, yards), ["other"] = At("other", 9, -20)
        };
        Assert.That(new ChannelledTargets(objects).Find("a", "target")?.ClosestYards, Is.EqualTo(closest));
        Assert.That(new ChannelledTargets(objects).YardsBetween("a", "target"), Is.EqualTo(yards));

        static SniffObjectInfo At(string guid, uint entry, float x) => new() { Guid = guid, Entry = entry, ObjectType = UniversalHighGuid.Creature, Map = 0, FirstPosition = [x, 0, 0] };
    }

    [TestCase(0, true)]
    [TestCase(1500, false, Description = "a timer of its own")]
    public void AnEmoteInTheMomentOfAHitAnswersIt(int after, bool isAnswer)
    {
        foreach (var guid in new[] { "a", "striker" })
            sniff.Objects[new UniversalGuid { Entry = guid[0] }] = new SniffObjectInfo { Guid = guid, Entry = Entry };
        for (int i = 0; i < 6; ++i)
        {
            Add(SniffEventType.SpellCast, i * 4000, "striker", spell: Butchering);
            sniff.Events[^1].Target = "a";
            Add(SniffEventType.Emote, i * 4000 + after);
            sniff.Events[^1].Emote = i % 2 == 0 ? 43 : 441;
        }
        var record = Observe();
        Assert.That((record.EmotesOfHits?.To, record.Actions.ContainsKey(AmbientKey.Emotes)), Is.EqualTo((isAnswer ? Butchering : (uint?)null, !isAnswer)));
    }

    [TestCase(0, 50u)]
    [TestCase(400, null, Description = "something else plays it")]
    public void TheSoundOfAnEmoteIsAPartOfIt(int after, uint? expected)
    {
        for (int i = 0; i < 6; ++i)
        {
            Add(SniffEventType.ObjectSound, i * 20000 + after);
            sniff.Events[^1].Sound = 50;
            Add(SniffEventType.Emote, i * 20000);
            sniff.Events[^1].Emote = 35;
        }
        Assert.That(Observe().Actions[AmbientKey.Emotes].Sound, Is.EqualTo(expected));
    }

    /// <summary>A guard appears where a creature dies, and casts something then.</summary>
    [Test]
    public void WhatAppearsAfterADeathKnowsNothingOfIt()
    {
        for (int i = 0; i < 4; ++i)
        {
            Add(SniffEventType.Death, i * 50000, $"boss{i}");
            Add(SniffEventType.Spawn, i * 50000 + 100, $"guard{i}");
            Add(SniffEventType.SpellCast, i * 50000 + 1700, $"guard{i}", spell: Butchering);
        }
        Assert.That(Observe().Actions[AmbientKey.Of(Butchering)].AfterDeath, Is.Null);
    }

    [Test]
    public void ManyAfterOneDeathTellNothing()
    {
        foreach (var guid in new[] { "a", "b", "c", "d" })
            Add(SniffEventType.InRange, 0, guid);
        Add(SniffEventType.Death, 10000, "boss");
        foreach (var guid in new[] { "a", "b", "c", "d" })
            Add(SniffEventType.SpellCast, 11000, guid, spell: Butchering);
        Assert.That(Observe().Actions[AmbientKey.Of(Butchering)].AfterDeath, Is.Null);
    }

    [TestCase(200, 4000)]
    [TestCase(3000, null, Description = "a timer does not wait for deaths")]
    public void WhatFollowsEachDeathIsNoTimer(int spread, int? after)
    {
        Add(SniffEventType.InRange, 0);
        for (int i = 0; i < 4; ++i)
        {
            Add(SniffEventType.Death, i * 50000, $"boss{i}");
            Add(SniffEventType.SpellCast, i * 50000 + 4000 + i * spread / 4, spell: Butchering);
        }
        Assert.That(Observe().Actions[AmbientKey.Of(Butchering)].AfterDeath?.Min, Is.EqualTo(after));
    }

    [TestCase(5, 9000, 3)]
    [TestCase(4, 9000, null, Description = "too few lives")]
    [TestCase(5, 4000, null, Description = "the next one could come yet")]
    public void WhatAllDoThreeTimesInTheirLifeIsAList(int creatures, long life, int? expected)
    {
        for (int i = 0; i < creatures; ++i)
        {
            var (guid, start) = ($"c{i}", i * 10000);
            Add(SniffEventType.Spawn, start, guid);
            for (int cast = 1; cast <= 3; ++cast)
                Add(SniffEventType.SpellCast, start + cast * 1200, guid, Butchering);
            Add(SniffEventType.Despawn, start + life, guid);
        }
        Assert.That(Observe().Actions[AmbientKey.Of(Butchering)].TimesOfAll, Is.EqualTo(expected));
    }

    private void AddHitOfPlayer(long time, uint spell)
    {
        sniff.Events.Add(new SniffEvent { Type = SniffEventType.SpellCast, TimeMs = time, Packet = sniff.Events.Count, Guid = "player", ObjectType = UniversalHighGuid.Player, Spell = spell, Target = "a" });
    }

    /// <summary>Each spell of the player hit it too rarely to be the reason alone.</summary>
    [TestCase(0, true)]
    [TestCase(1000, false)]
    public void SeveralSpellsOfPlayersMakeItCast(int after, bool isAnswer)
    {
        AddCreature("a", Entry);
        Add(SniffEventType.InRange, 0);
        for (uint i = 1; i <= 4; ++i)
        {
            AddHitOfPlayer(i * 12000, 200 + i);
            Add(SniffEventType.SpellCast, i * 12000 + after, spell: Butchering);
        }
        var record = Observe();
        Assert.That(record.AnswersToSeveral.Select(a => a.Reaction.To), Is.EqualTo(isAnswer ? new uint[] { 201, 202, 203, 204 } : []));
        Assert.That(record.Actions.ContainsKey(AmbientKey.Of(Butchering)), Is.EqualTo(!isAnswer));
    }

    [TestCase(0, true)]
    [TestCase(400, false)]
    public void AnEmoteInTheMomentOfASpellBelongsToIt(int after, bool isTogether)
    {
        Add(SniffEventType.InRange, 0);
        for (int i = 1; i <= 6; ++i)
        {
            sniff.Events.Add(new SniffEvent { Type = SniffEventType.Emote, TimeMs = i * 9000, Packet = sniff.Events.Count, Guid = "a", Entry = Entry, ObjectType = UniversalHighGuid.Creature, Emote = 15 });
            Add(SniffEventType.SpellCast, i * 9000 + after, spell: Butchering);
        }
        var record = Observe();
        Assert.That((record.TogetherOf(AmbientKey.Emotes), record.TogetherOf(AmbientKey.Of(Butchering))),
            Is.EqualTo(isTogether ? (AmbientKey.Of(Butchering), AmbientKey.Of(Butchering)) : ((AmbientKey?)null, (AmbientKey?)null)));
    }

    [TestCase(true, 1, Description = "the hit makes it cast, and hostile")]
    [TestCase(false, 0, Description = "a fight begins")]
    public void AnAnswerCanComeWithTheReactionToTheEnemy(bool isHit, int casts)
    {
        AddCreature("a", Entry);
        AddCreature("cannon", 9);
        Add(SniffEventType.InRange, 0);
        if (isHit)
            sniff.Events.Add(new SniffEvent { Type = SniffEventType.SpellCast, TimeMs = 20000, Packet = sniff.Events.Count, Guid = "cannon", Entry = 9, ObjectType = UniversalHighGuid.Creature, Spell = 77, Targets = ["a"] });
        Add(SniffEventType.AiReaction, 20000);
        Add(SniffEventType.SpellCast, 20000, spell: Butchering);
        Add(SniffEventType.Death, 20000);
        var record = new AmbientObserver(Substitute.For<IDbcSpellService>()).Observe([sniff], null).Single(r => r.Entry == Entry);
        Assert.That(record.Actions.GetValueOrDefault(AmbientKey.Of(Butchering))?.Count ?? 0, Is.EqualTo(casts));
    }

    /// <summary>The player clicks an egg: it gives the player something and is gone.</summary>
    [TestCase(true, true)]
    [TestCase(false, false, Description = "a scene can come of the click")]
    public void WhatAClickEndsNeedsNoScene(bool isGone, bool isOfScript)
    {
        const uint click = 200;
        for (int i = 0; i < 4; ++i)
        {
            var (egg, time) = ($"egg{i}", 20000 * (i + 1));
            sniff.Objects[new UniversalGuid { Entry = (uint)i }] = new SniffObjectInfo { Guid = egg, Entry = Entry, ObjectType = UniversalHighGuid.Creature };
            Add(SniffEventType.InRange, time - 9000, egg);
            sniff.Events.Add(new SniffEvent { Type = SniffEventType.PlayerSpellClick, TimeMs = time, Packet = sniff.Events.Count, Guid = egg, Entry = Entry, ObjectType = UniversalHighGuid.Creature });
            sniff.Events.Add(new SniffEvent { Type = SniffEventType.SpellCast, TimeMs = time + 200, Packet = sniff.Events.Count, Guid = "player", ObjectType = UniversalHighGuid.Player, Spell = click, Target = egg, Targets = [egg], ByPlayer = true });
            sniff.Events.Add(new SniffEvent { Type = SniffEventType.SpellCast, TimeMs = time + 300, Packet = sniff.Events.Count, Guid = egg, Entry = Entry, ObjectType = UniversalHighGuid.Creature, Spell = Butchering, Target = "player", Targets = ["player"] });
            if (isGone)
                Add(SniffEventType.Despawn, time + 300, egg);
        }
        var answer = Observe().Answers[Butchering];
        Assert.That((answer.Reaction.ByClick, answer.IsOfScript(Substitute.For<IDbcSpellService>())), Is.EqualTo((true, isOfScript)));
    }

    [TestCase(100, HitSource.Player, true)]
    [TestCase(5000, HitSource.Player, false)]
    [TestCase(100, HitSource.Creature, false, Description = "the observer of the fights knows these hits")]
    public void WhatComesWithItsDeathIsOfTheDeath(int untilDeath, HitSource source, bool isOfDeath)
    {
        Add(SniffEventType.InRange, 0);
        Add(SniffEventType.SpellCast, 20000, spell: Butchering);
        Add(SniffEventType.Death, 20000 + untilDeath);
        var record = Observe();
        var answer = new AmbientAnswer(new SpellReaction(Butchering, 200, default, 1, source), record.Actions[AmbientKey.Of(Butchering)]);
        Assert.That(record.IsOfDeath(answer), Is.EqualTo(isOfDeath));
    }

    [TestCase(true, true)]
    [TestCase(false, false, Description = "its aura ends on its own")]
    public void AnEndlessAuraWhichIsGoneAfterAWhileIsRemovedByTheScript(bool isEndless, bool ends)
    {
        var spells = Substitute.For<IDbcSpellService>();
        spells.Exists(Butchering).Returns(true);
        spells.GetSpellDuration(Butchering).Returns(isEndless ? System.TimeSpan.MaxValue : System.TimeSpan.FromSeconds(15));
        spells.GetSpellEffectsCount(Butchering).Returns(1);
        spells.GetSpellEffectType(Butchering, 0).Returns(SpellEffectType.ApplyAura);
        Add(SniffEventType.InRange, 0);
        for (int i = 1; i <= 3; ++i)
        {
            Add(SniffEventType.SpellCast, i * 24000, spell: Butchering);
            Add(SniffEventType.AuraRemoved, i * 24000 + 14000 + i * 100, spell: Butchering);
        }
        var seen = new AmbientObserver(spells).Observe([sniff], null).Single().Actions[AmbientKey.Of(Butchering)];
        Assert.That(seen.AuraEnds, Is.EqualTo(ends ? new TimeRange(14100, 14300) : (TimeRange?)null));
    }
}
