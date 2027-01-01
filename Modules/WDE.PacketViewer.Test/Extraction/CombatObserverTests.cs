using System;
using System.Collections.Generic;
using System.Linq;
using NSubstitute;
using NUnit.Framework;
using WDE.Common.Database;
using WDE.Common.DBC;
using WDE.Common.Services;
using WDE.PacketViewer.Extraction.Combat;
using WDE.PacketViewer.Extraction.Verification;
using WDE.PacketViewer.Extraction.Drafts;
using WDE.PacketViewer.Mcp.SniffEvents;
using WDE.PacketViewer.Processing.Processors;
using WDE.PacketViewer.Processing.Processors.Utils;
using WowPacketParser.Proto;

namespace WDE.PacketViewer.Test.Extraction;

public class CombatObserverTests
{
    private const uint Entry = 7, Cleave = 100, Rush = 200, Charge = 300;
    private readonly SniffEventCollector sniff = new(Substitute.For<IWaypointProcessor>(), Substitute.For<IChatEmoteSoundProcessor>(), Substitute.For<IRandomMovementDetector>(),
        Substitute.For<IDespawnDetector>(), Substitute.For<ISpellCastProcessor>(), Substitute.For<IAuraSlotTracker>(), Substitute.For<IUpdateObjectFollower>(), Substitute.For<IPlayerGuidFollower>(), Substitute.For<IUnitPositionFollower>(), Substitute.For<IMapAreaStore>());

    private void Add(SniffEventType type, long time, uint? spell = null, uint? castTime = null, string guid = "a") => sniff.Events.Add(new SniffEvent
    {
        Type = type, TimeMs = time, Packet = sniff.Events.Count, Guid = guid, Entry = Entry, ObjectType = UniversalHighGuid.Creature, Spell = spell, CastTimeMs = castTime
    });

    [TestCase(SniffEventType.SpellCastStart)]
    [TestCase(SniffEventType.SpellCastFailed)]
    public void ACastWhichNeverEndsIsKnown(SniffEventType begin)
    {
        Add(begin, 100, Cleave, 3000);
        Add(SniffEventType.SpellCastStart, 5000, Cleave + 1, 1000);
        Add(SniffEventType.SpellCast, 6000, Cleave + 1);
        Add(SniffEventType.CombatEnter, 30000);
        Add(SniffEventType.CombatExit, 50000);

        Assert.That(Observe().UnfinishedSpells, Is.EqualTo(new[] { Cleave }));
    }

    [Test]
    public void WhatAnotherSpellCastsIsNotUnfinished()
    {
        Add(SniffEventType.SpellCastStart, 100, Cleave, 0);
        sniff.Events[^1].Triggered = true;
        Add(SniffEventType.CombatEnter, 30000);
        Add(SniffEventType.CombatExit, 50000);

        Assert.That(Observe().UnfinishedSpells, Is.Empty);
    }

    [Test]
    public void WhatIsDraftedIsNotUnfinished()
    {
        Add(SniffEventType.CombatEnter, 0);
        Add(SniffEventType.SpellCastFailed, 3000, Cleave, 1000);
        Add(SniffEventType.CombatExit, 20000);

        var record = Observe();

        Assert.That(record.UnfinishedSpells.Intersect(record.Spells.Keys), Is.Empty);
    }

    private CombatRecord Observe() => Observe(Substitute.For<IDbcSpellService>());
    private CombatRecord Observe(IDbcSpellService spells, ICachedDatabaseProvider? database = null) => new CombatObserver(database ?? Substitute.For<ICachedDatabaseProvider>(), spells).Observe([sniff], null, default).Single(r => r.Entry == Entry);

    [SetUp]
    public void Clear()
    {
        sniff.Events.Clear();
        sniff.Objects.Clear();
    }

    [Test]
    public void ASwingWhichDoesNotComeIsNoSecondCast()
    {
        Add(SniffEventType.CombatEnter, 0);
        Add(SniffEventType.SpellCastStart, 3000, Cleave, 0);
        Add(SniffEventType.SpellCastStart, 4240, Cleave, 0);
        Add(SniffEventType.SpellCast, 4500, Cleave);
        Add(SniffEventType.SpellCastStart, 15000, Cleave, 0);
        Assert.That(Observe().Spells[Cleave].Repeat, Is.EqualTo(new[] { 12000 }));
    }

    /// <summary>The kill makes it cast, no matter how long the fight is.</summary>
    [TestCase(300, true)]
    [TestCase(4000, false)]
    public void WhatComesAfterEachKillIsNoTimer(int after, bool isAfterDeaths)
    {
        Add(SniffEventType.CombatEnter, 0);
        foreach (var death in new[] { 7000, 21000, 40000, 52000 })
        {
            Add(SniffEventType.Death, death, guid: $"enemy{death}");
            Add(SniffEventType.SpellCastStart, death + after, Rush, 1500);
        }
        Add(SniffEventType.CombatExit, 60000);
        var record = Observe();
        Assert.That((record.SpellsAfterDeaths.Contains(Rush), record.Spells.ContainsKey(Rush)), Is.EqualTo((isAfterDeaths, !isAfterDeaths)));
    }

    /// <summary>It stopped with everything: it can't reach its enemy, or it is stunned. With one spell nothing tells that.</summary>
    [TestCase(Charge, 6000)]
    [TestCase(Cleave, 36000)]
    public void SilenceOfACreatureWhichCastsNothingTellsNothing(uint other, int longestWithout)
    {
        Add(SniffEventType.CombatEnter, 0);
        Add(SniffEventType.SpellCast, 2000, Cleave);
        Add(SniffEventType.SpellCast, 4000, other);
        Add(SniffEventType.SpellCast, 8000, Cleave);
        Add(SniffEventType.SpellCast, 14000, other);
        Add(SniffEventType.CombatExit, 50000);
        Assert.That(Observe().Spells[Cleave].LongestWhileCasting, Is.EqualTo(longestWithout));
    }

    /// <summary>Old clients get no target with the start.</summary>
    [TestCase("a", 1, 0)]
    [TestCase("b", 0, 1)]
    public void TheEndOfACastTellsItsTarget(string target, int onSelf, int onOthers)
    {
        Add(SniffEventType.CombatEnter, 0);
        Add(SniffEventType.SpellCastStart, 3000, Cleave, 1500);
        Add(SniffEventType.SpellCast, 4500, Cleave);
        sniff.Events[^1].Targets = [target];
        Add(SniffEventType.CombatExit, 9000);
        var seen = Observe().Spells[Cleave];
        Assert.That((seen.OnSelf, seen.OnOthers), Is.EqualTo((onSelf, onOthers)));
    }

    /// <summary>The dragon 27608 only breathes at the drake 27629 and never swings at it.</summary>
    [Test]
    public void WhoWasHitBySpellsIsTheEnemyOfTheDeath([Values] bool wasHit)
    {
        for (int i = 0; i < 3; ++i)
        {
            Add(SniffEventType.CombatEnter, i * 100_000, guid: $"c{i}");
            Add(SniffEventType.SpellCast, i * 100_000 + 3000, Cleave, guid: $"c{i}");
            sniff.Events[^1].Target = wasHit ? "drake" : "player";
            Add(SniffEventType.SpellCast, i * 100_000 + 20_000, Rush, guid: $"c{i}");
            sniff.Events[^1].Target = "drake";
            Add(SniffEventType.Death, i * 100_000 + 20_000, guid: $"c{i}");
        }
        var record = Observe();
        Assert.That(record.DeathSpells.Select(d => d.Spell), Is.EqualTo(new[] { Rush }));
        Assert.That(record.DeathSpellsOnEnemy, wasHit ? Is.EqualTo(new[] { Rush }) : Is.Empty);
    }

    [Test]
    public void ACreatureWhichIsKilledAtOnceFought()
    {
        for (int i = 0; i < 2; ++i)
        {
            Add(SniffEventType.AiReaction, i * 10000, guid: $"c{i}");
            Add(SniffEventType.SpellCastStart, i * 10000 + 5, Rush, 1500, $"c{i}");
            sniff.Events[^1].Target = "player";
            Add(SniffEventType.Death, i * 10000 + 200, guid: $"c{i}");
        }
        var record = Observe();
        Assert.That(record.Fights, Has.Count.EqualTo(2));
        Assert.That(record.Spells[Rush].First, Is.EqualTo(new[] { 5, 5 }));
        Assert.That(record.DeathSpells, Is.Empty);
    }

    [Test]
    public void AFightWhichBeginsAgainAtOnceIsTheSame()
    {
        Add(SniffEventType.CombatEnter, 0);
        Add(SniffEventType.SpellCastStart, 500, Rush, 0);
        Add(SniffEventType.CombatExit, 2000);
        Add(SniffEventType.CombatEnter, 3000);
        Add(SniffEventType.CombatExit, 20000);
        Add(SniffEventType.CombatEnter, 40000);
        var fights = Observe().Fights;
        Assert.That(fights.Select(f => (f.StartMs, f.EndMs)), Is.EqualTo(new (long?, long)[] { (0, 20000), (40000, 40000) }));
    }

    /// <summary>Its timers can have begun again.</summary>
    [Test]
    public void TimesOverTheEndOfAFightTellNothing()
    {
        Add(SniffEventType.CombatEnter, 0);
        Add(SniffEventType.SpellCast, 500, Cleave);
        Add(SniffEventType.CombatExit, 2000);
        Add(SniffEventType.CombatEnter, 3000);
        Add(SniffEventType.SpellCast, 9000, Cleave);
        Add(SniffEventType.SpellCast, 9500, Rush);
        Add(SniffEventType.SpellCast, 19000, Cleave);
        var record = Observe();
        Assert.That(record.Spells[Cleave].Repeat, Is.EqualTo(new[] { 10000 }));
        Assert.That(record.Spells[Rush].First, Is.Empty);
    }

    /// <summary>In sight for exactly as long as the cast takes: the start was not told.</summary>
    [Test]
    public void ACastWhoseEndIsSeenFirstBeganBefore()
    {
        var spells = Substitute.For<IDbcSpellService>();
        spells.GetSpellCastingTime(Rush).Returns(TimeSpan.FromMilliseconds(3000));
        Add(SniffEventType.InRange, 0);
        Add(SniffEventType.CombatEnter, 0);
        Add(SniffEventType.SpellCast, 3004, Rush);
        Add(SniffEventType.SpellCastStart, 3700, Rush, 3000);
        Assert.That(Observe(spells).Spells[Rush].Repeat, Is.EqualTo(new[] { 3696 }));
    }

    [TestCase(2900, Description = "the client is told that it sees the enemy before it is told of the fight")]
    [TestCase(3100)]
    public void WhoSeesTheEnemyAgainBeginsANewFight(long reaction)
    {
        Add(SniffEventType.CombatEnter, 0);
        Add(SniffEventType.SpellCastStart, 500, Rush, 0);
        Add(SniffEventType.CombatExit, 2000);
        foreach (var (time, type) in new[] { (reaction, SniffEventType.AiReaction), (3000L, SniffEventType.CombatEnter) }.OrderBy(e => e.Item1))
            Add(type, time);
        Add(SniffEventType.SpellCastStart, 3600, Rush, 0);
        Assert.That(Observe().Spells[Rush].Repeat, Is.Empty);
    }

    [Test]
    public void AFightWithoutACastBeginsWhenItSeesTheEnemy()
    {
        for (int i = 0; i < 3; ++i)
        {
            Add(SniffEventType.CombatEnter, i * 100000);
            Add(SniffEventType.AiReaction, i * 100000 + 9000);
            Add(SniffEventType.SpellCastStart, i * 100000 + 9000, Rush, 0);
            Add(SniffEventType.AiReaction, i * 100000 + 15000);
            Add(SniffEventType.CombatExit, i * 100000 + 20000);
        }
        var record = Observe();
        Assert.That(record.Spells[Rush].First, Is.EqualTo(new[] { 0, 0, 0 }));
        Assert.That(record.Fights[0].Reactions, Is.EqualTo(new[] { 15000L }));
    }

    [TestCase(100, 0)]
    [TestCase(50, 5000, Description = "it fought already, and turns to another enemy")]
    public void WhoIsHurtHasFoughtBeforeItSeesTheEnemy(float health, int first)
    {
        Add(SniffEventType.CombatEnter, 0);
        Add(SniffEventType.AiReaction, 5000);
        sniff.Events[^1].HealthPct = health;
        Add(SniffEventType.SpellCastStart, 5000, Rush, 0);
        Add(SniffEventType.CombatExit, 20000);
        Assert.That(Observe().Spells[Rush].First, Is.EqualTo(new[] { first }));
    }

    [TestCase(false, true)]
    [TestCase(true, false, Description = "it saw the enemy: an event of the aggro")]
    public void WhatBringsTheEnemyIsNoSpellOfTheFight(bool seesEnemy, bool isBetween)
    {
        foreach (var start in new[] { 10000, 40000, 70000 })
        {
            if (seesEnemy)
                Add(SniffEventType.AiReaction, start);
            Add(SniffEventType.SpellCast, start, Rush);
            Add(SniffEventType.CombatEnter, start);
            Add(SniffEventType.CombatExit, start + 12000);
        }
        Assert.That(Observe().SpellsBetweenFights.Contains(Rush), Is.EqualTo(isBetween));
    }

    [Test]
    public void TheFirstStrikeIsASpellOfTheFight()
    {
        foreach (var start in new[] { 10000, 40000, 70000 })
        {
            Add(SniffEventType.SpellCast, start - 10, Rush);
            sniff.Events[^1].Target = "enemy";
            Add(SniffEventType.CombatEnter, start);
            Add(SniffEventType.CombatExit, start + 12000);
        }
        Assert.That(Observe().SpellsBetweenFights, Is.Empty);
    }

    /// <summary>The next enemy comes in the same moment: nobody tells that the last fight was over.</summary>
    [Test]
    public void WhatBringsTheNextEnemyIsNoSpellOfTheFight()
    {
        Add(SniffEventType.CombatEnter, 0);
        foreach (var time in new[] { 10000, 40000, 70000 })
        {
            Add(SniffEventType.SpellCast, time, Rush);
            Add(SniffEventType.AiReaction, time);
        }
        Add(SniffEventType.CombatExit, 90000);
        Assert.That(Observe().SpellsBetweenFights, Is.EqualTo(new[] { Rush }));
    }

    [TestCase(3, 0, true)]
    [TestCase(3, 900, false, Description = "each of them has a timer")]
    [TestCase(2, 0, false, Description = "two can meet")]
    public void WhatManyCastTogetherIsASignal(int casters, int apart, bool isSignal)
    {
        for (int i = 0; i < casters; ++i)
            Add(SniffEventType.CombatEnter, 0, guid: $"c{i}");
        for (long time = 5000; time < 60000; time += 16000)
            for (int i = 0; i < casters; ++i)
                Add(SniffEventType.SpellCast, time + i * apart, Rush, guid: $"c{i}");
        Assert.That(Observe().CommonSpells.Contains(Rush), Is.EqualTo(isSignal));
    }

    [TestCase(31000, false, true)]
    [TestCase(45000, false, false, Description = "no timer")]
    [TestCase(31000, true, false, Description = "somebody killed them")]
    public void WhoDiesByItselfHasATimer(long life, bool hasFought, bool isTimer)
    {
        foreach (var (guid, spawn, ms) in new[] { ("a", 0L, 30000L), ("b", 100000L, life) })
        {
            Add(SniffEventType.Spawn, spawn, guid: guid);
            if (hasFought)
                Add(SniffEventType.CombatEnter, spawn + 20000, guid: guid);
            Add(SniffEventType.Death, spawn + ms, guid: guid);
        }
        Add(SniffEventType.CombatEnter, 200000, guid: "c");
        Assert.That(Observe().QuietDeaths.Timer != null, Is.EqualTo(isTimer));
        Assert.That(Observe().QuietDeaths.Question != null, Is.EqualTo(isTimer));
    }

    [TestCase(3, 51000, false, true)]
    [TestCase(3, 60000, false, false, Description = "no timer")]
    [TestCase(2, 51000, false, false, Description = "two can meet")]
    [TestCase(3, 51000, true, false, Description = "a fight can be the reason")]
    public void AStateWhichComesAlwaysSoLongAfterTheSpawnIsTold(int creatures, long last, bool hasFought, bool isTold)
    {
        for (int i = 0; i < creatures; ++i)
        {
            Add(SniffEventType.Spawn, i * 100_000, guid: $"c{i}");
            if (hasFought)
                Add(SniffEventType.CombatEnter, i * 100_000 + 20_000, guid: $"c{i}");
            Add(SniffEventType.StandState, i * 100_000 + (i == creatures - 1 ? last : 50_000), guid: $"c{i}");
            sniff.Events[^1].Id = 8;
        }
        var states = Observe().TimedStates.Find().ToList();
        Assert.That(states.Select(s => (s.What, s.Count)), isTold ? Is.EqualTo(new[] { ("its stand state from 0 to 8", 3) }) : Is.Empty);
    }

    /// <summary>The other fight has a timer: it saw a new enemy in the moment of the cast.</summary>
    [Test]
    public void ACastInTheMomentOfALateReactionCanBeOfATimer()
    {
        Add(SniffEventType.CombatEnter, 0);
        Add(SniffEventType.AiReaction, 6000);
        Add(SniffEventType.SpellCastStart, 6000, Rush, 0);
        Add(SniffEventType.CombatExit, 20000);
        Add(SniffEventType.CombatEnter, 100000);
        Add(SniffEventType.AiReaction, 101000);
        Add(SniffEventType.SpellCastStart, 107000, Rush, 0);
        Assert.That(Observe().Spells[Rush].First, Is.EqualTo(new[] { 6000, 6000 }));
    }

    [TestCase(1000, 1)]
    [TestCase(5000, 0, Description = "what it does on itself some time before the fight is not of the fight")]
    public void ACastOnItselfInTheMomentOfTheAggroIsOfTheFight(long fight, int casts)
    {
        Add(SniffEventType.SpellCast, 1000, Rush);
        Add(SniffEventType.CombatEnter, fight);
        Add(SniffEventType.SpellCast, fight + 3000, Cleave);
        Assert.That(Observe().Spells.GetValueOrDefault(Rush)?.First.Count ?? 0, Is.EqualTo(casts));
    }

    [Test]
    public void AnAnswerToAPlayerIsNotOfTheFight()
    {
        Add(SniffEventType.GossipSelect, 0);
        Add(SniffEventType.SpellCastStart, 50, Rush, 0);
        sniff.Events[^1].Target = "player";
        Add(SniffEventType.CombatEnter, 500);
        Add(SniffEventType.SpellCastStart, 3000, Cleave, 0);
        Assert.That(Observe().Spells.Keys, Is.EqualTo(new[] { Cleave }));
    }

    [Test]
    public void OnlyTheEndOfACastTellsThatAnotherSpellMadeIt()
    {
        Add(SniffEventType.CombatEnter, 0);
        Add(SniffEventType.SpellCastStart, 3000, Rush, 3000);
        Add(SniffEventType.SpellCast, 3000, Cleave);
        Add(SniffEventType.SpellCast, 6000, Rush);
        sniff.Events[^1].Triggered = true;
        Assert.That(Observe().Spells.Keys, Is.EqualTo(new[] { Cleave }));
    }

    [TestCase(false, new int[0], 4000)]
    [TestCase(true, new[] { 43000 }, 4000, Description = "it fights with the shield")]
    public void TheTimeOfAShieldIsNoPauseOfASpell(bool attacksInIt, int[] repeat, int first)
    {
        Add(SniffEventType.CombatEnter, 0);
        Add(SniffEventType.SpellCast, 4000, Cleave);
        Add(SniffEventType.AuraApplied, 6000, Charge);
        if (attacksInIt)
        {
            Add(SniffEventType.SpellCast, 20000, Rush);
            sniff.Events[^1].Target = "player";
        }
        Add(SniffEventType.AuraRemoved, 46000, Charge);
        Add(SniffEventType.SpellCast, 47000, Cleave);
        Add(SniffEventType.CombatExit, 50000);
        var seen = Observe().Spells[Cleave];
        Assert.That((seen.First.Single(), seen.Repeat), Is.EqualTo((first, repeat)));
    }

    [TestCase(SpellAuraType.ModStun, 40000, new[] { 10000 })]
    [TestCase(SpellAuraType.ModStun, 25500, new[] { 10000, 34000 }, Description = "a short one")]
    [TestCase(SpellAuraType.ModResistance, 40000, new[] { 10000, 34000 })]
    public void APauseWithAStunIsNoPauseOfASpell(SpellAuraType aura, int end, int[] repeat)
    {
        var spells = Substitute.For<IDbcSpellService>();
        spells.Exists(Charge).Returns(true);
        spells.GetSpellEffectsCount(Charge).Returns(1);
        spells.GetSpellAuraType(Charge, 0).Returns(aura);
        Add(SniffEventType.CombatEnter, 0);
        Add(SniffEventType.SpellCast, 4000, Cleave);
        Add(SniffEventType.SpellCast, 14000, Cleave);
        Add(SniffEventType.AuraApplied, 24000, Charge);
        sniff.Events[^1].DurationMs = 20000;
        Add(SniffEventType.AuraRemoved, end, Charge);
        Add(SniffEventType.SpellCast, 48000, Cleave);
        Add(SniffEventType.CombatExit, 50000);
        Assert.That(Observe(spells).Spells[Cleave].Repeat, Is.EqualTo(repeat));
    }

    [Test]
    public void SeveralCastsAtOnceAreOneStepOfAPair()
    {
        for (int i = 0; i < 2; ++i)
        {
            Add(SniffEventType.CombatEnter, i * 60000);
            Add(SniffEventType.SpellCast, i * 60000 + 9000, Rush);
            for (int j = 0; j < 3; ++j)
                Add(SniffEventType.SpellCast, i * 60000 + 9001, Cleave);
            Add(SniffEventType.CombatExit, i * 60000 + 20000);
        }
        Assert.That(SpellPairs.Find(Observe().Fights, [Rush, Cleave]).Select(p => p.Spell), Is.EqualTo(new[] { Cleave }));
    }

    /// <summary>It digs again and again, and finds something in some of the holes.</summary>
    [TestCase(2500, 1)]
    [TestCase(900, 0, Description = "the waits are too different")]
    public void AStepOfWhatItDoesAllTheTimeIsNoSpellOfTheFight(int secondWait, int steps)
    {
        void Dig(long time, int? finds)
        {
            Add(SniffEventType.SpellCast, time, Rush);
            if (finds is { } wait)
                Add(SniffEventType.SpellCast, time + wait, Charge);
        }
        Dig(0, 2400);
        Dig(20000, null);
        Dig(40000, null);
        Add(SniffEventType.CombatEnter, 60000);
        Dig(65000, secondWait);
        Add(SniffEventType.CombatExit, 80000);
        var record = Observe();
        Assert.That((record.StepsOfAnyTime.Count, record.Spells.ContainsKey(Charge)), Is.EqualTo((steps, steps == 0)));
    }

    [TestCase(false, new[] { Charge })]
    [TestCase(true, new uint[0], Description = "it ends without a fight, too")]
    public void AnAuraUntilTheFightIsTold(bool endsAlone, uint[] told)
    {
        var spells = Substitute.For<IDbcSpellService>();
        spells.Exists(Charge).Returns(true);
        for (int i = 0; i < 2; ++i)
        {
            Add(SniffEventType.AuraApplied, i * 60000, Charge);
            Add(SniffEventType.AuraRemoved, i * 60000 + 30000, Charge);
            if (endsAlone && i == 1)
                continue;
            Add(SniffEventType.CombatEnter, i * 60000 + 30000);
            Add(SniffEventType.CombatExit, i * 60000 + 40000);
        }
        Assert.That(Observe(spells).AurasUntilFight.Find().Select(a => a.Spell), Is.EqualTo(told));
    }

    [TestCase(false, SpellFamily.Generic, new[] { Charge })]
    [TestCase(true, SpellFamily.Generic, new uint[0], Description = "a spell of the creature makes it")]
    [TestCase(false, SpellFamily.DemonHunter, new uint[0], Description = "the player makes it")]
    public void ATriggeredCastWithoutAReasonIsTold(bool isExplained, SpellFamily family, uint[] unexplained)
    {
        var spells = Substitute.For<IDbcSpellService>();
        spells.Exists(Arg.Any<uint>()).Returns(true);
        spells.GetSpellEffectsCount(Rush).Returns(1);
        spells.GetSpellEffectTriggerSpell(Rush, 0).Returns(isExplained ? Charge : 0);
        spells.GetSpellFamily(Charge).Returns(family);
        Add(SniffEventType.CombatEnter, 0);
        Add(SniffEventType.SpellCast, 2000, Rush);
        for (int i = 0; i < 3; ++i)
        {
            Add(SniffEventType.SpellCast, 4000 + i * 5000, Charge);
            sniff.Events[^1].Triggered = true;
        }
        Assert.That(Observe(spells).UnexplainedCasts, Is.EqualTo(unexplained));
    }

    [TestCase(5000, new[] { Rush }, Description = "two timers don't end together again and again")]
    [TestCase(0, new uint[0], Description = "an event of the aggro casts both")]
    public void TwoSpellsAlwaysInTheSameUpdateAreOne(int after, uint[] following)
    {
        for (int i = 0; i < 2; ++i)
        {
            var (start, unit) = (i * 100000, $"c{i}");
            Add(SniffEventType.CombatEnter, start, guid: unit);
            Add(SniffEventType.SpellCast, start + after, Cleave, guid: unit);
            Add(SniffEventType.SpellCastStart, start + after, Rush, 2500, guid: unit);
            Add(SniffEventType.SpellCast, start + 30000, Cleave, guid: unit);
        }
        Assert.That(Observe().FollowingSpells.Keys, Is.EqualTo(following));
    }

    [TestCase(-400, true)]
    [TestCase(0, true, Description = "the packet of the fight has it, too")]
    [TestCase(-20000, false)]
    [TestCase(20000, false)]
    public void WhatMakesItFightIsTold(int change, bool isTold)
    {
        const uint immune = 256;
        for (int i = 1; i <= 3; ++i)
        {
            void AddFight() => Add(SniffEventType.CombatEnter, i * 100000);
            if (change >= 0)
                AddFight();
            Add(SniffEventType.UnitFlagsChanged, i * 100000 + change);
            (sniff.Events[^1].OldValue, sniff.Events[^1].Id) = (immune, 0);
            if (change < 0)
                AddFight();
            Add(SniffEventType.CombatExit, i * 100000 + 30000);
        }
        Assert.That(Observe().Enablers.Describe(null)?.Contains("ImmuneToPc") == true, Is.EqualTo(isTold));
    }

    [TestCase(SniffEventType.Despawn, 1)]
    [TestCase(SniffEventType.Death, 0)]
    public void WhoChangesItsFactionAndLivesGivesUp(SniffEventType end, int surrenders)
    {
        const uint friendly = 35;
        Add(SniffEventType.CombatEnter, 0);
        Add(SniffEventType.FactionChanged, 20000);
        sniff.Events[^1].Id = friendly;
        Add(end, 26000);
        Assert.That(Observe().Surrenders, Is.EqualTo(Enumerable.Repeat(new Surrender(1, 2, friendly, "a"), surrenders)));
    }

    [TestCase(20000, null)]
    [TestCase(10000, 100f)]
    public void WhoHealsItselfWhileItGivesUpHadLessHealth(long healsAt, float? health)
    {
        Add(SniffEventType.CombatEnter, 0);
        Add(SniffEventType.SpellCast, healsAt, 163492);
        (sniff.Events[^1].HealthPct, sniff.Events[^1].InCombat, sniff.Events[^1].Targets) = (100, true, ["a"]);
        Add(SniffEventType.FactionChanged, 20000);
        sniff.Events[^1].Id = 35;
        Add(SniffEventType.Despawn, 26000);
        Assert.That(Observe().Surrenders.Single().HealthPct, Is.EqualTo(health));
    }

    [Test]
    public void WhoIsCharmedDoesNotGiveUp()
    {
        const uint charm = 52488;
        var spells = Substitute.For<IDbcSpellService>();
        spells.Exists(charm).Returns(true);
        spells.GetSpellEffectsCount(charm).Returns(1);
        spells.GetSpellAuraType(charm, 0).Returns(SpellAuraType.ModCharm);
        Add(SniffEventType.CombatEnter, 0);
        Add(SniffEventType.AuraApplied, 20000, charm);
        Add(SniffEventType.FactionChanged, 20500);
        sniff.Events[^1].Id = 1610;
        Add(SniffEventType.Despawn, 26000);
        Assert.That(Observe(spells).Surrenders, Is.Empty);
    }

    [TestCase(200, 0, Description = "other fights begin with the faction")]
    [TestCase(null, 1)]
    public void TheFactionOfAFightIsNoSurrender(int? inOtherFight, int surrenders)
    {
        Add(SniffEventType.CombatEnter, 0);
        Add(SniffEventType.FactionChanged, 20000);
        sniff.Events[^1].Id = 1692;
        Add(SniffEventType.Despawn, 26000);
        if (inOtherFight is { } after)
        {
            Add(SniffEventType.CombatEnter, 100000, guid: "b");
            Add(SniffEventType.FactionChanged, 100000 + after, guid: "b");
            sniff.Events[^1].Id = 1692;
        }
        Assert.That(Observe().Surrenders, Has.Count.EqualTo(surrenders));
    }

    [Test]
    public void WhoGetsItsOwnFactionBackDoesNotGiveUp()
    {
        const uint own = 14, lent = 1692;
        Add(SniffEventType.CombatEnter, 0);
        Add(SniffEventType.FactionChanged, 0);
        (sniff.Events[^1].Id, sniff.Events[^1].OldValue) = (lent, own);
        Add(SniffEventType.FactionChanged, 30000);
        (sniff.Events[^1].Id, sniff.Events[^1].OldValue) = (own, lent);
        Add(SniffEventType.CombatExit, 31000);
        Assert.That(Observe().Surrenders, Is.Empty);
    }

    [TestCase(15f, 0u, 1, Description = "nobody can attack it any more")]
    [TestCase(60f, 0u, 0, Description = "it has too much health")]
    [TestCase(15f, 256u, 0, Description = "it was so before")]
    public void WhoCanNotBeAttackedAnyMoreGivesUp(float health, uint before, int surrenders)
    {
        Add(SniffEventType.CombatEnter, 0);
        Add(SniffEventType.SpellCast, 5000, Cleave);
        sniff.Events[^1].HealthPct = health;
        Add(SniffEventType.UnitFlagsChanged, 20000);
        (sniff.Events[^1].Id, sniff.Events[^1].OldValue) = ((uint)GameDefines.UnitFlags.ImmuneToPc, before);
        Add(SniffEventType.CombatExit, 27000);
        Assert.That(Observe().Surrenders, Has.Count.EqualTo(surrenders));
    }

    [Test]
    public void WhatComesAfterItGivesUpIsNoTimer()
    {
        Add(SniffEventType.CombatEnter, 0);
        Add(SniffEventType.SpellCast, 5000, Cleave);
        Add(SniffEventType.FactionChanged, 20000);
        sniff.Events[^1].Id = 35;
        Add(SniffEventType.SpellCast, 30000, Rush);
        var record = Observe();
        Assert.That(record.Spells.Keys, Is.EqualTo(new[] { Cleave }));
        Assert.That(record.SpellsAfterSurrender, Is.EqualTo(new[] { Rush }));
    }

    [Test]
    public void TheAiOfAControlledCreatureCastsNothing()
    {
        Add(SniffEventType.CombatEnter, 0);
        Add(SniffEventType.SpellCast, 5000, Cleave);
        Add(SniffEventType.SpellCast, 9000, Rush);
        sniff.Events[^1].WhileControlled = true;
        var record = Observe();
        Assert.That(record.Spells.Keys, Is.EqualTo(new[] { Cleave }));
        Assert.That(record.CastWhileControlled.Spells, Is.EqualTo(new[] { Rush }));
    }

    [Test]
    public void LinesWhichThePlayerDoesNotUnderstandAreOnlyCounted()
    {
        Add(SniffEventType.CombatEnter, 0);
        for (int i = 0; i < 2; ++i)
        {
            Add(SniffEventType.Chat, 100 + i);
            sniff.Events[^1].UnclearText = "Anu ri dieb";
        }
        var record = Observe();
        Assert.That((record.UnclearLines, record.FirstUnclearLine, record.Said.Count), Is.EqualTo((2, 1, 0)));
    }

    [Test]
    public void TheFactionAfterTheSpawn()
    {
        for (int i = 0; i < 2; ++i)
        {
            Add(SniffEventType.Spawn, i * 100000, guid: "c" + i);
            Add(SniffEventType.FactionChanged, i * 100000 + 500 + i * 400, guid: "c" + i);
            sniff.Events[^1].Id = 14;
            Add(SniffEventType.CombatEnter, i * 100000 + 1000, guid: "c" + i);
        }
        Assert.That(Observe().SpawnFaction, Is.EqualTo(new SpawnFaction(14, new TimeRange(500, 900), 2, 1, "c0")));
    }

    [TestCase(false, false, Description = "the fight only happens to begin then")]
    [TestCase(true, true)]
    public void ACastBeforeAFightIsForAnEnemyOrForABystander(bool attacksItLater, bool isOfFight)
    {
        const uint Dummy = 8;
        var database = Substitute.For<ICachedDatabaseProvider>();
        sniff.Objects[new UniversalGuid { Entry = Dummy }] = new SniffObjectInfo { Guid = "dummy", Entry = Dummy, ObjectType = UniversalHighGuid.Creature };
        Add(SniffEventType.SpellCast, 0, Rush);
        sniff.Events[^1].Target = "dummy";
        Add(SniffEventType.CombatEnter, 100);
        Add(SniffEventType.SpellCast, 3000, Charge);
        sniff.Events[^1].Target = attacksItLater ? "dummy" : "player";
        Add(SniffEventType.CombatExit, 9000);
        Assert.That(Observe(Substitute.For<IDbcSpellService>(), database).Spells.ContainsKey(Rush), Is.EqualTo(isOfFight));
    }

    [TestCase(1, false)]
    [TestCase(2, true, Description = "a boss does it again and again")]
    public void ATeleportOfOnceIsAStepOfAScene(int casts, bool isOfFight)
    {
        var spells = Substitute.For<IDbcSpellService>();
        spells.Exists(Rush).Returns(true);
        spells.GetSpellEffectsCount(Rush).Returns(1);
        spells.GetSpellEffectType(Rush, 0).Returns(SpellEffectType.TeleportUnits);
        spells.GetSpellEffectTargetType(Rush, 0).Returns((SpellTarget.UnitCaster, SpellTarget.DestDb));
        Add(SniffEventType.CombatEnter, 0);
        for (int i = 0; i < casts; ++i)
            Add(SniffEventType.SpellCast, 5000 + i * 20000, Rush);
        Add(SniffEventType.CombatExit, 60000);
        Assert.That(Observe(spells).Spells.ContainsKey(Rush), Is.EqualTo(isOfFight));
    }

    [TestCase(4, false, SpawnSpellKind.Script)]
    [TestCase(4, true, SpawnSpellKind.Aura, Description = "the addon of the creature has such auras")]
    [TestCase(2, false, SpawnSpellKind.Unclear, Description = "only some of them do it")]
    [TestCase(2, true, SpawnSpellKind.Unclear)]
    public void WhatDoesASpellOfEverySpawn(int casts, bool isEndlessAura, SpawnSpellKind kind)
    {
        var spells = Substitute.For<IDbcSpellService>();
        spells.Exists(Rush).Returns(isEndlessAura);
        spells.GetSpellDuration(Rush).Returns(TimeSpan.MaxValue);
        spells.GetSpellEffectsCount(Rush).Returns(1);
        spells.GetSpellEffectType(Rush, 0).Returns(SpellEffectType.ApplyAura);
        for (int i = 0; i < 4; ++i)
        {
            Add(SniffEventType.Spawn, i * 100000, guid: $"c{i}");
            if (i >= casts)
                continue;
            Add(SniffEventType.SpellCastStart, i * 100000 + 300, Rush, 1500, guid: $"c{i}");
            Add(SniffEventType.SpellCast, i * 100000 + 1800, Rush, guid: $"c{i}");
        }
        Assert.That(Observe(spells).SpawnSpells[Rush], Is.EqualTo(new SpawnSpell(Rush, casts, kind)));
    }

    [TestCase(true, true)]
    [TestCase(false, false, Description = "a buff which ends comes again in the fight")]
    public void WhatItKeepsForeverSoonAfterItsSpawnIsNotOfTheFight(bool isEndless, bool isOfSpawn)
    {
        var spells = Substitute.For<IDbcSpellService>();
        spells.Exists(Rush).Returns(true);
        spells.GetSpellDuration(Rush).Returns(isEndless ? TimeSpan.MaxValue : TimeSpan.FromSeconds(20));
        spells.GetSpellEffectsCount(Rush).Returns(1);
        spells.GetSpellEffectType(Rush, 0).Returns(SpellEffectType.ApplyAura);
        for (int i = 0; i < 2; ++i)
        {
            Add(SniffEventType.Spawn, i * 100000, guid: $"c{i}");
            Add(SniffEventType.CombatEnter, i * 100000 + 800, guid: $"c{i}");
            Add(SniffEventType.SpellCast, i * 100000 + 2500, Rush, guid: $"c{i}");
        }
        var record = Observe(spells);
        Assert.That((record.SpawnSpells.ContainsKey(Rush), record.Spells.ContainsKey(Rush)), Is.EqualTo((isOfSpawn, !isOfSpawn)));
    }

    [TestCase(true)]
    [TestCase(false, Description = "a boss which channels only in fights")]
    public void AChannelWithoutAnEndIsNoTimer(bool isSeenInPeace)
    {
        var spells = Substitute.For<IDbcSpellService>();
        spells.Exists(Rush).Returns(true);
        spells.GetSpellDuration(Rush).Returns(TimeSpan.MaxValue);
        spells.GetAttributes<SpellAttr1>(Rush).Returns(SpellAttr1.IsSelfChannelled);
        Add(SniffEventType.InRange, 0);
        if (isSeenInPeace)
            sniff.Events[^1].Channels = new SniffChannelling(Rush, null);
        Add(SniffEventType.CombatEnter, 5000);
        Add(SniffEventType.SpellCast, 9000, Rush);
        Add(SniffEventType.SpellCast, 11000, Cleave);
        Add(SniffEventType.CombatExit, 15000);
        var record = Observe(spells);
        Assert.That((record.EndlessChannels.Contains(Rush), record.Spells.ContainsKey(Rush)), Is.EqualTo((isSeenInPeace, !isSeenInPeace)));
    }

    [TestCase(0, false, Description = "a script gives up the fight for a scene")]
    [TestCase(4000, true)]
    public void ASpellInTheMomentOfANewFactionIsNoTimer(int before, bool isOfFight)
    {
        Add(SniffEventType.CombatEnter, 0);
        Add(SniffEventType.SpellCast, 9000, Rush);
        sniff.Events[^1].Target = sniff.Events[^1].Guid;
        Add(SniffEventType.FactionChanged, 9000 + before);
        Add(SniffEventType.CombatExit, 60000);
        Assert.That(Observe().Spells.ContainsKey(Rush), Is.EqualTo(isOfFight));
    }

    [TestCase(1200, 1)]
    [TestCase(2500, 0, Description = "two timers")]
    public void TwoSpellsWithTheSamePauseAreAPair(int second, int pairs)
    {
        Add(SniffEventType.CombatEnter, 0);
        Add(SniffEventType.SpellCast, 5000, Rush);
        Add(SniffEventType.SpellCast, 6000, Cleave);
        Add(SniffEventType.SpellCast, 25000, Rush);
        Add(SniffEventType.SpellCast, 25000 + second, Cleave);
        Add(SniffEventType.CombatExit, 60000);
        Assert.That(SpellPairs.Find(Observe().Fights, [Rush, Cleave]), Has.Count.EqualTo(pairs));
    }

    [TestCase(1f, true)]
    [TestCase(90f, false, Description = "it speaks and casts when the fight begins")]
    public void ALineWithACastOfANearlyDeadOneIsNotOfTheAggro(float health, bool isOfSpell)
    {
        for (int i = 0; i < 3; ++i)
        {
            Add(SniffEventType.CombatEnter, i * 100000, guid: $"c{i}");
            Add(SniffEventType.SpellCast, i * 100000 + 1000, Rush, guid: $"c{i}");
            sniff.Events[^1].HealthPct = health;
            sniff.Events.Add(new SniffEvent { Type = SniffEventType.Chat, TimeMs = i * 100000 + 1100, Packet = sniff.Events.Count, Guid = $"c{i}", Entry = Entry, ObjectType = UniversalHighGuid.Creature, Text = $"Never {i}!" });
            Add(SniffEventType.CombatExit, i * 100000 + 2300, guid: $"c{i}");
        }
        var record = Observe();
        Assert.That((record.Lines.Any(l => l.When == CombatCast.Aggro), record.SpellLines.OfSpells.Contains(Rush)), Is.EqualTo((!isOfSpell, isOfSpell)));
    }

    [TestCase(9000, 2400, true)]
    [TestCase(9000, 3400, false, Description = "the wait is another one each time")]
    [TestCase(0, 2400, false, Description = "two regular timers stay together, too")]
    public void ASpellWithAnExactWaitAfterAnotherIsItsNextStep(int laterEachTime, int lastWait, bool isStep)
    {
        for (int i = 0; i < 3; ++i)
        {
            Add(SniffEventType.CombatEnter, i * 100000, guid: $"c{i}");
            Add(SniffEventType.SpellCast, i * 100000 + 5000 + i * laterEachTime, Cleave, guid: $"c{i}");
            Add(SniffEventType.SpellCast, i * 100000 + 5000 + i * laterEachTime + (i == 2 ? lastWait : 2300), Rush, guid: $"c{i}");
            Add(SniffEventType.CombatExit, i * 100000 + 60000, guid: $"c{i}");
        }
        var record = Observe();
        Assert.That(record.StepsOfFights.Select(s => (s.Spell, s.First)), Is.EqualTo(isStep ? new[] { (Rush, Cleave) } : []));
        Assert.That(record.Spells.ContainsKey(Rush), Is.EqualTo(!isStep));
    }

    [TestCase(2, true)]
    [TestCase(5000, false)]
    public void WhatComesWithAFeignedDeathIsAStepOfIt(int feignsAfter, bool isStep)
    {
        var spells = Substitute.For<IDbcSpellService>();
        spells.Exists(Cleave).Returns(true);
        spells.GetSpellEffectsCount(Cleave).Returns(1);
        spells.GetSpellDuration(Cleave).Returns(TimeSpan.MaxValue);
        spells.GetSpellEffectType(Cleave, 0).Returns(SpellEffectType.ApplyAura);
        spells.GetSpellAuraType(Cleave, 0).Returns(SpellAuraType.FeignDeath);
        Add(SniffEventType.CombatEnter, 0);
        Add(SniffEventType.SpellCast, 20000, Rush);
        Add(SniffEventType.SpellCast, 20000 + feignsAfter, Cleave);
        sniff.Events[^1].Target = sniff.Events[^1].Guid;
        Add(SniffEventType.CombatExit, 90000);
        Assert.That(Observe(spells).SpellsWithFeignedDeath, Is.EqualTo(isStep ? new[] { Rush, Cleave } : []));
    }

    [TestCase(3, true)]
    [TestCase(1, false)]
    public void AnAuraWhichOthersHaveWithoutAFightIsNoPartOfIt(int seenWithIt, bool isKept)
    {
        var spells = Substitute.For<IDbcSpellService>();
        spells.Exists(Rush).Returns(true);
        spells.GetSpellDuration(Rush).Returns(TimeSpan.MaxValue);
        spells.GetSpellEffectsCount(Rush).Returns(1);
        spells.GetSpellEffectType(Rush, 0).Returns(SpellEffectType.ApplyAura);
        for (int i = 0; i < seenWithIt; ++i)
        {
            Add(SniffEventType.InRange, i * 1000, guid: $"p{i}");
            Add(SniffEventType.AuraApplied, i * 1000 + 2, Rush, guid: $"p{i}");
        }
        Add(SniffEventType.CombatEnter, 50000);
        Add(SniffEventType.SpellCast, 50100, Rush);
        sniff.Events[^1].Target = sniff.Events[^1].Guid;
        Add(SniffEventType.CombatExit, 90000);
        Assert.That(Observe(spells).KeptAuras, Is.EqualTo(isKept ? new[] { Rush } : []));
    }

    [TestCase(true, 2000, true)]
    [TestCase(true, 4000, false, Description = "the pause is another one each time")]
    [TestCase(false, 2000, false, Description = "only in fights: the line can be the one of the aggro")]
    public void ACastAfterALineIsNoPartOfTheFight(bool alsoInPeace, int secondPause, bool isAfterLine)
    {
        void Say(long time, string guid) => sniff.Events.Add(new SniffEvent { Type = SniffEventType.Chat, TimeMs = time, Packet = sniff.Events.Count, Guid = guid, Entry = Entry, ObjectType = UniversalHighGuid.Creature, Text = "Who goes there?!" });
        if (!alsoInPeace)
            Add(SniffEventType.CombatEnter, 900);
        Say(1000, "a");
        Add(SniffEventType.SpellCast, 3000, Rush);
        Add(SniffEventType.CombatEnter, 99000, guid: "b");
        Say(100000, "b");
        Add(SniffEventType.SpellCast, 100000 + secondPause, Rush, guid: "b");
        Add(SniffEventType.CombatExit, 160000, guid: "b");
        Assert.That(Observe().SpellsAfterLines.Contains(Rush), Is.EqualTo(isAfterLine));
    }

    [TestCase("Boulder Rush", 9000, 1)]
    [TestCase("Boulder Rush", 30000, 0, Description = "also without the channel")]
    [TestCase("Cleave", 9000, 0, Description = "nothing tells that it belongs to it")]
    public void TicksOfAChannelHaveNoTimer(string name, long last, int ticks)
    {
        var spells = Substitute.For<IDbcSpellService>();
        spells.SpellCount.Returns(2);
        spells.Exists(default).ReturnsForAnyArgs(true);
        spells.GetName(Rush).Returns("Boulder Rush");
        spells.GetName(Charge).Returns(name);
        spells.GetSpellDuration(Rush).Returns(System.TimeSpan.FromSeconds(5));
        Add(SniffEventType.CombatEnter, 0);
        Add(SniffEventType.SpellCast, 5000, Rush);
        foreach (var time in new[] { 6000, 7000, 8000, last })
            Add(SniffEventType.SpellCast, time, Charge);
        Add(SniffEventType.CombatExit, 60000);
        var record = Observe(spells);
        Assert.That((record.Ticks.Count, record.Spells.ContainsKey(Charge)), Is.EqualTo((ticks, ticks == 0)));
    }

    [TestCase("Boulder Rush (Charge)", true, Description = "the parts of one ability")]
    [TestCase("Cleave", false)]
    public void APartOfAnAbilityIsLeftOutAtOnce(string name, bool isPart)
    {
        var spells = Substitute.For<IDbcSpellService>();
        spells.SpellCount.Returns(2);
        spells.Exists(default).ReturnsForAnyArgs(true);
        spells.GetName(Rush).Returns("Boulder Rush");
        spells.GetName(Charge).Returns(name);
        Add(SniffEventType.CombatEnter, 0);
        Add(SniffEventType.SpellCast, 8000, Rush);
        Add(SniffEventType.SpellCastStart, 8060, Charge, 850);
        Assert.That(Observe(spells).FollowingSpells.ContainsKey(Charge), Is.EqualTo(isPart));
    }

    [Test]
    public void WhatItCastsWhenItSpawnsOrGoesIsNotOfTheFight()
    {
        for (int i = 0; i < 2; ++i)
        {
            var (start, unit) = (i * 100000, $"c{i}");
            Add(SniffEventType.Spawn, start, guid: unit);
            Add(SniffEventType.CombatEnter, start, guid: unit);
            Add(SniffEventType.SpellCast, start, Rush, guid: unit);
            Add(SniffEventType.SpellCast, start + 5000, Cleave, guid: unit);
            Add(SniffEventType.SpellCast, start + 20000, Charge, guid: unit);
            Add(i == 0 ? SniffEventType.Death : SniffEventType.Despawn, start + 20400, guid: unit);
        }
        var record = Observe();
        Assert.That(record.SpawnSpells.Keys, Is.EqualTo(new[] { Rush }));
        Assert.That(record.FarewellSpells, Is.EqualTo(new[] { Charge }));
        Assert.That(record.Spells.Keys, Is.EqualTo(new[] { Cleave }));
    }

    [Test]
    public void ASpellBeforeTheDespawnIsNotOfTheFight()
    {
        foreach (var guid in new[] { "a", "b" })
        {
            Add(SniffEventType.CombatEnter, 0, guid: guid);
            Add(SniffEventType.SpellCast, 2000, Rush, guid: guid);
            Add(SniffEventType.SpellCastStart, 20000, Charge, 500, guid);
            Add(SniffEventType.SpellCast, 20500, Charge, guid: guid);
            Add(SniffEventType.Despawn, 21700, guid: guid);
        }
        var record = Observe();
        Assert.That(record.Spells.Keys, Is.EqualTo(new[] { Rush }));
        Assert.That(record.FarewellSpells, Is.EqualTo(new[] { Charge }));
    }

    [TestCase(0, 0, true, true)]
    [TestCase(0, 300, false, true, Description = "killed at once, so nothing tells if it is of the beginning or of the end")]
    [TestCase(20000, 20300, false, false)]
    public void ACastOfAFightWhichIsOverAtOnceIsNoFarewell(long cast, long death, bool onlyReacts, bool isPossiblyOfTheBeginning)
    {
        foreach (var guid in new[] { "a", "b" })
        {
            Add(onlyReacts ? SniffEventType.AiReaction : SniffEventType.CombatEnter, 0, guid: guid);
            Add(SniffEventType.SpellCast, cast, Charge, guid: guid);
            Add(SniffEventType.Death, death, guid: guid);
        }
        Assert.That(Observe().FarewellSpells.Contains(Charge), Is.Not.EqualTo(isPossiblyOfTheBeginning));
    }

    [TestCase(9000, false)]
    [TestCase(8000, true, Description = "a second before the end")]
    public void ACastInTheMomentOfTheExitIsNotOfTheFight(long time, bool isOfFight)
    {
        Add(SniffEventType.CombatEnter, 0);
        Add(SniffEventType.SpellCast, time, Charge);
        sniff.Events[^1].Target = "a";
        Add(SniffEventType.CombatExit, 9002);
        var record = Observe();
        Assert.That((record.Spells.ContainsKey(Charge), record.FarewellSpells.Contains(Charge)), Is.EqualTo((isOfFight, !isOfFight)));
    }

    [TestCase(12000, 0, true)]
    [TestCase(13000, 0, false, Description = "a second later")]
    [TestCase(12000, 20000, false, Description = "one of them comes again")]
    public void SpellsWhichWereCastOnceTogetherAreAStep(long second, long again, bool isStep)
    {
        Add(SniffEventType.CombatEnter, 0);
        Add(SniffEventType.SpellCast, 12000, Rush);
        Add(SniffEventType.SpellCast, second, Charge);
        if (again > 0)
            Add(SniffEventType.SpellCast, again, Rush);
        Add(SniffEventType.CombatExit, 30000);
        Assert.That(Observe().StepSpells, isStep ? Is.EquivalentTo(new[] { Rush, Charge }) : Is.Empty);
    }

    [TestCase(8000, 0f, new[] { Rush, Charge })]
    [TestCase(1000, 0f, new uint[0], Description = "too soon after each other to tell")]
    [TestCase(8000, 50f, new uint[0], Description = "one is also cast in the fight, the other one can be a timer")]
    public void ItLivesOnWithoutHealth(int pause, float chargeBefore, uint[] steps)
    {
        Add(SniffEventType.CombatEnter, 0);
        if (chargeBefore > 0)
            AddCast(10000, Charge, chargeBefore);
        AddCast(30000, Rush, 0);
        AddCast(30000 + pause, Charge, 0);
        Add(SniffEventType.CombatExit, 60000);
        Assert.That(Observe().FeignedDeathSpells, Is.EquivalentTo(steps));

        void AddCast(long time, uint spell, float pct)
        {
            Add(SniffEventType.SpellCast, time, spell);
            sniff.Events[^1].HealthPct = pct;
        }
    }

    [TestCase(0f, 0f, new[] { Rush, Charge })]
    [TestCase(0.01f, 0f, new[] { Rush, Charge }, Description = "one point of health is left")]
    [TestCase(0f, 40f, new[] { Charge }, Description = "one is also cast in the fight")]
    [TestCase(1f, 0f, new uint[0], Description = "it has health")]
    public void WhatABossCastsWhenItSeemsToDieIsNoTimer(float health, float rushBefore, uint[] steps)
    {
        var spells = Substitute.For<IDbcSpellService>();
        spells.Exists(Charge).Returns(true);
        spells.GetSpellEffectsCount(Charge).Returns(1);
        spells.GetSpellAuraType(Charge, 0).Returns(SpellAuraType.FeignDeath);
        Add(SniffEventType.CombatEnter, 0);
        if (rushBefore > 0)
            AddCast(10000, Rush, rushBefore);
        AddCast(30000, Rush, health);
        AddCast(30000, Charge, health);
        Add(SniffEventType.CombatExit, 60000);
        var record = Observe(spells);
        Assert.That(record.FeignedDeathSpells, Is.EquivalentTo(steps));

        void AddCast(long time, uint spell, float pct)
        {
            Add(SniffEventType.SpellCast, time, spell);
            sniff.Events[^1].HealthPct = pct;
            sniff.Events[^1].Targets = ["a"];
        }
    }

    [Test]
    public void ASpellOfAnotherSpellIsLeftOut()
    {
        foreach (var guid in new[] { "a", "b", "c" })
        {
            Add(SniffEventType.CombatEnter, 0, guid: guid);
            Add(SniffEventType.SpellCast, 2000, Rush, guid: guid);
            Add(SniffEventType.SpellCastStart, 2002, Charge, 850, guid);
        }
        var record = Observe();
        Assert.That(record.Spells.Keys, Is.EqualTo(new[] { Rush }));
        Assert.That(record.FollowingSpells, Is.EqualTo(new Dictionary<uint, uint> { [Charge] = Rush }));
    }

    [Test]
    public void ASpellOfAnyTimeIsNoSpellOfTheFight()
    {
        for (int i = 0; i < 4; ++i)
            Add(SniffEventType.SpellCast, i * 10000, Charge);
        // the last one before the fight begins it
        Add(SniffEventType.SpellCast, 58000, Rush);
        Add(SniffEventType.CombatEnter, 60000);
        Add(SniffEventType.SpellCast, 63000, Charge);
        Add(SniffEventType.SpellCast, 66000, Rush);
        var record = Observe();
        Assert.That(record.Spells.Keys, Is.EqualTo(new[] { Rush }));
        Assert.That(record.SpellsOfAnyTime, Is.EqualTo(new[] { Charge }));
    }

    [Test]
    public void AnInterruptedCastWhichBeginsAgainIsOne()
    {
        Add(SniffEventType.CombatEnter, 0);
        Add(SniffEventType.SpellCastStart, 3000, Rush, 1500);
        Add(SniffEventType.SpellCastStart, 4200, Rush, 1500);
        Add(SniffEventType.SpellCast, 5700, Rush);
        Add(SniffEventType.SpellCastStart, 23000, Rush, 1500);
        Assert.That(Observe().Spells[Rush].Repeat, Is.EqualTo(new[] { 20000 }));
    }

    private void Say(string text, long time)
    {
        Add(SniffEventType.Chat, time);
        sniff.Events[^1].Text = text;
    }

    [TestCase(4, 300, 10, true)]
    [TestCase(1, 300, 10, false, Description = "it can respawn there")]
    [TestCase(4, 5000, 10, false, Description = "much later")]
    [TestCase(4, 300, 200, false, Description = "far away")]
    public void WhoComesRightAfterALineIsCalledByIt(int count, int afterMs, float yards, bool isCalled)
    {
        const uint skeleton = 23970;
        Add(SniffEventType.CombatEnter, 0);
        sniff.Objects[new UniversalGuid { Entry = Entry }] = new SniffObjectInfo { Guid = "a", Entry = Entry, ObjectType = UniversalHighGuid.Creature, FirstPosition = [0, 0, 0] };
        Say("Their fate shall be yours!", 5000);
        for (int i = 0; i < count; ++i)
        {
            sniff.Objects[new UniversalGuid { Entry = skeleton, KindCase = UniversalGuid.KindOneofCase.Guid64, Guid64 = new UniversalGuid64 { Low = (ulong)i + 1 } }] = new SniffObjectInfo { Guid = "s" + i, Entry = skeleton, ObjectType = UniversalHighGuid.Creature, FirstPosition = [yards, i, 0] };
            Add(SniffEventType.Spawn, 5000 + afterMs, guid: "s" + i);
            sniff.Events[^1].Entry = skeleton;
        }
        Add(SniffEventType.CombatExit, 60000);

        Assert.That(Observe().SpellLines.Others.Single().ToString().Contains($"{count}x creature {skeleton} appears right after it"), Is.EqualTo(isCalled));
    }

    [Test]
    public void ALineAtTheSameHealthIsNoTimer()
    {
        Assert.That(new UnexplainedLine("a", [new(9000, 49.5f), new(31000, 46)]).ToString(), Does.Contain("rather its health, below 50%"));
        Assert.That(new UnexplainedLine("a", [new(9000, 99), new(10000, 30)]).ToString(), Does.Contain("rather a timer"));
        Assert.That(new UnexplainedLine("a", [new(9000, 99) { Listener = 7 }]).ToString(), Does.Contain("said to creature 7"));
        Assert.That(new UnexplainedLine("a", [new(9000, 99), new(31000, 97)]).ToString(), Does.Not.Contain("rather"));
        Assert.That(new UnexplainedLine("a", [new(9000, 85) { IsUnhurt = true }, new(31000, 85) { IsUnhurt = true }]).ToString(), Does.Not.Contain("rather"));
    }

    [TestCase(17000, 17000, true)]
    [TestCase(17000, 40000, false)]
    [TestCase(1000, 2000, false)]
    public void LinesWithEvenPausesAreATimer(int pause, int longestPause, bool isTimer)
    {
        Add(SniffEventType.CombatEnter, 0);
        long time = 8000;
        foreach (var (text, next) in new[] { ("One", pause), ("Two", longestPause), ("Three", pause), ("One", pause) })
        {
            Say(text, time);
            time += next;
        }
        Add(SniffEventType.Death, time + 5000);
        var record = Observe();
        Assert.That(record.Lines.Any(l => l.When == CombatCast.Timed), Is.EqualTo(isTimer));
        Assert.That(record.SpellLines.Others.Count, Is.EqualTo(isTimer ? 0 : 3));
        if (isTimer)
            Assert.That((record.Lines[0].Line.Texts, record.Lines[0].Timer!.First), Is.EqualTo((new[] { "One", "Two", "Three" }, new[] { 8000 })));
    }

    [TestCase(1619, true)]
    [TestCase(2200, false)]
    public void TwoLinesAtTheEndOfACastAreEnough(int secondWait, bool isOfSpell)
    {
        Add(SniffEventType.CombatEnter, 0);
        foreach (var (time, wait) in new[] { (4000, 1618), (14000, secondWait) })
        {
            Add(SniffEventType.SpellCastStart, time, Rush, 1500);
            Add(SniffEventType.SpellCast, time + 1500, Rush);
            Say("The %s throws a bomb.", time + wait);
        }
        Add(SniffEventType.Death, 60000);
        Assert.That(Observe().SpellLines.Before?.Spell, Is.EqualTo(isOfSpell ? Rush : (uint?)null));
    }

    [Test]
    public void ALineWithACastBelongsToTheSpell()
    {
        Add(SniffEventType.CombatEnter, 0);
        foreach (var time in new[] { 10000, 30000, 50000 })
        {
            Say("The ground will shake!", time);
            Say("It shakes the ground", time);
            sniff.Events[^1].ChatType = (int)CreatureTextType.BossEmote;
            Add(SniffEventType.SpellCastStart, time + 100, Rush, 2000);
            Add(SniffEventType.SpellCast, time + 2100, Rush);
            Add(SniffEventType.SpellCast, time + 5000, Cleave);
        }
        // by accident at the same time as a spell which is cast mostly without it
        Say("Is it over?", 55010);
        Add(SniffEventType.Death, 60000);
        Say("At last...", 60000);
        var lines = Observe().SpellLines;
        Assert.That(lines.OfSpells.Select(l => l.Key), Is.EqualTo(new[] { Rush }));
        Assert.That(lines.OfSpells[Rush].Select(l => l.Text), Is.EqualTo(new[] { "The ground will shake!", "It shakes the ground" }));
        Assert.That(lines.Others.Select(l => l.ToString()), Is.EqualTo(new[] { "'Is it over?' (after 55 s)" }));
    }

    [Test]
    public void ALineAtTheSpawnIsNotOfTheFightAfterIt()
    {
        foreach (var start in new[] { 0, 20000, 40000 })
        {
            Add(SniffEventType.Spawn, start);
            Say("The feast has arrived!", start + 140);
            Add(SniffEventType.CombatEnter, start + 700);
            Say("DIE!", start + 800);
            Add(SniffEventType.Death, start + 9000);
        }
        var record = Observe();
        Assert.That(record.Spawns, Is.EqualTo(3));
        Assert.That(record.Lines.Select(l => (l.When, l.Chance, l.Line.Text)), Is.EquivalentTo(new[] { (CombatCast.Spawn, 100, "The feast has arrived!"), (CombatCast.Aggro, 100, "DIE!") }));
    }

    [Test]
    public void EmotesInFightsAreExplained()
    {
        void Emote(int emote, long time)
        {
            Add(SniffEventType.Emote, time);
            sniff.Events[^1].Emote = emote;
        }

        Add(SniffEventType.CombatEnter, 0);
        for (int i = 1; i <= 3; ++i)
        {
            Add(SniffEventType.SpellCast, i * 10000, Rush);
            Emote(53, i * 10000 + 900);
            sniff.Events.Add(new SniffEvent { Type = SniffEventType.Death, TimeMs = i * 10000 + 5000, Guid = $"other{i}", ObjectType = UniversalHighGuid.Creature });
            Emote(15, i * 10000 + 5100);
            Emote(1, i * 10000 + 8000);
        }
        var notes = Observe().LineNotes;
        Assert.That(notes.Single(n => n.Contains("emote 53")), Does.Contain("0.9 s after"));
        Assert.That(notes.Single(n => n.Contains("emote 15")), Does.Contain("somebody dies"));
        Assert.That(notes.Any(n => n.Contains("emote 1 ")), Is.False);
    }

    [TestCase(0, true)]
    [TestCase(3000, false)]
    public void ASpellWithACastBarCastsNothingWhenItBegins(int castTime, bool follows)
    {
        Add(SniffEventType.CombatEnter, 0);
        Add(SniffEventType.SpellCast, 9000, Cleave);
        Add(SniffEventType.SpellCastStart, 9000, Rush, (uint)castTime);
        Assert.That(Observe().FollowingSpells.ContainsKey(Cleave), Is.EqualTo(follows));
    }

    [Test]
    public void ASpellWithoutItsOwnStartIsCastByTheOneWhichBegins()
    {
        Add(SniffEventType.CombatEnter, 0);
        Add(SniffEventType.SpellCast, 3000, Charge);
        Add(SniffEventType.SpellCastStart, 3000, Rush, 0);
        Add(SniffEventType.SpellCast, 3000, Rush);
        // this one comes alone, too
        Add(SniffEventType.SpellCast, 9000, Cleave);
        Add(SniffEventType.SpellCastStart, 9000, Rush, 0);
        Add(SniffEventType.SpellCast, 20000, Cleave);
        var record = Observe();
        Assert.That(record.FollowingSpells, Is.EqualTo(new Dictionary<uint, uint> { [Charge] = Rush }));
        Assert.That(record.Spells.Keys, Is.EquivalentTo(new[] { Rush, Cleave }));
    }

    [Test]
    public void ACastOnAnEnemyBeginsTheFight()
    {
        Add(SniffEventType.AiReaction, 0);
        Add(SniffEventType.SpellCastStart, 2000, Cleave, 0);
        Add(SniffEventType.SpellCastStart, 2010, Rush, 0);
        sniff.Events[^1].Target = "player";
        Add(SniffEventType.CombatEnter, 2400);
        // (nobody is hit by the first one)
        Assert.That(Observe().Spells.Select(s => (s.Key, s.Value.First.Single())), Is.EqualTo(new[] { (Rush, 0) }));
    }

    [Test]
    public void ACastBeforeTheClientKnowsOfTheFightBelongsToIt()
    {
        Add(SniffEventType.AiReaction, 1000);
        Add(SniffEventType.SpellCastStart, 1000, Rush, 2500);
        Add(SniffEventType.CombatEnter, 1100);
        Add(SniffEventType.SpellCast, 3500, Rush);
        // it dies while it casts
        Add(SniffEventType.SpellCastFailed, 9000, Rush, 2500);
        var seen = Observe().Spells[Rush];
        Assert.That(seen.First, Is.EqualTo(new[] { 0 }));
        Assert.That(seen.Repeat, Is.EqualTo(new[] { 8000 }));
    }

    /// <summary>The first cast was half done when the player came in sight, so its start is not in the sniff.</summary>
    [TestCase(6000, 3000)]
    [TestCase(1000, 1500, Description = "nobody saw a cast bar: it had none")]
    public void ACastCanBeginBeforeItIsInSight(int inRange, int pause)
    {
        var spells = Substitute.For<IDbcSpellService>();
        spells.GetSpellCastingTime(Rush).Returns(TimeSpan.FromMilliseconds(1500));
        Add(SniffEventType.InRange, inRange);
        sniff.Events[^1].InCombat = true;
        Add(SniffEventType.SpellCast, 7000, Rush);
        Add(SniffEventType.SpellCastStart, 8500, Rush, 1500);
        Assert.That(Observe(spells).Spells[Rush].Repeat, Is.EqualTo(new[] { pause }));
    }

    [TestCase(1200, true)]
    [TestCase(100, false, Description = "it begins the fight")]
    [TestCase(9000, false, Description = "nothing to do with the fight")]
    public void WhatPreparesAFightIsNotOfTheFight(int before, bool isPreparing)
    {
        for (int i = 1; i < 5; ++i)
        {
            Add(SniffEventType.SpellCast, i * 60000 - before, Rush);
            Add(SniffEventType.CombatEnter, i * 60000);
            Add(SniffEventType.CombatExit, i * 60000 + 9000);
        }
        // the end of the fight before was not told yet
        Add(SniffEventType.SpellCast, 500000, Rush);
        sniff.Events[^1].InCombat = true;
        Assert.That(Observe().PreparingSpells, isPreparing ? Is.EqualTo(new[] { Rush }) : Is.Empty);
    }

    [TestCase(0, true)]
    [TestCase(3000, false, Description = "a script waits always the same time")]
    public void LinesCanWaitAfterASpell(int drift, bool isTold)
    {
        for (int i = 0; i < 4; ++i)
        {
            var guid = $"c{i}";
            Add(SniffEventType.CombatEnter, i * 60000, guid: guid);
            Add(SniffEventType.SpellCast, i * 60000 + 9000 * i, Rush, guid: guid);
            Add(SniffEventType.Chat, i * 60000 + 9000 * i + 3500 + i * 200 + i % 2 * drift, guid: guid);
            sniff.Events[^1].Text = $"line {i % 2}";
        }
        var before = Observe().SpellLines.Before;
        Assert.That(before?.After, Is.EqualTo(isTold ? new TimeRange(3500, 4100) : (TimeRange?)null));
        Assert.That(before?.Line.Texts, isTold ? Is.EquivalentTo(new[] { "line 0", "line 1" }) : Is.Null);
    }
}
