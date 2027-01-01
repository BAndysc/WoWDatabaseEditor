using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using NSubstitute;
using NUnit.Framework;
using WDE.Common.Parameters;
using WDE.Common.Services;
using WDE.PacketViewer.Extraction;
using WDE.PacketViewer.Extraction.Combat;
using WDE.PacketViewer.Extraction.Drafts;
using WDE.PacketViewer.Extraction.Verification;
using WowPacketParser.Proto;
using WDE.PacketViewer.Extraction.Extractors;
using WDE.PacketViewer.Mcp.SniffEvents;

namespace WDE.PacketViewer.Test.Extraction;

[FixtureLifeCycle(LifeCycle.InstancePerTestCase)]
public class CreatureVerifierTests
{
    private const uint Entry = 7, Bolt = 100, Shield = 200;
    private const int FightLength = 30000;

    private readonly IDbcSpellService spells = Substitute.For<IDbcSpellService>();
    private readonly EmoteNames emotes = new(Substitute.For<IParameterFactory>());
    private CombatRecord fights = null!;
    private ScriptedCreature script = null!;

    [SetUp]
    public void Clear()
    {
        spells.SpellCount.Returns(1);
        spells.Exists(Arg.Any<uint>()).Returns(true);
        fights = new CombatRecord { Entry = Entry };
        script = new ScriptedCreature { Origin = ScriptOrigin.Draft, Events = 1 };
    }

    /// <summary>Fights in which the spell was cast at these times.</summary>
    private void Fought(uint spell, params int[][] casts)
    {
        var seen = new CombatObservation { Spell = spell };
        foreach (var times in casts)
        {
            var fight = new Fight { Guid = "c", FirstPacket = 1, StartMs = 0, SeenFromMs = 0, EndMs = Math.Max(FightLength, times.LastOrDefault()) };
            fight.Casts.AddRange(times.Select(t => new FightCast(spell, t, t, 100, false)));
            fights.Fights.Add(fight);
            seen.First.AddRange(times.Take(1));
            seen.Repeat.AddRange(times.Zip(times.Skip(1), (a, b) => b - a));
            seen.OnOthers += times.Length;
        }
        if (seen.OnOthers > 0)
            fights.Spells = new Dictionary<uint, CombatObservation> { [spell] = seen };
    }

    private void Casts(CombatSpell how, int chance = 100) => script.Casts.Add(new ScriptedCast(new ScriptPlace(ScriptPart.Event, 0), chance, how.Spell, how));

    private static CombatSpell Timed(int firstMin, int firstMax, int repeatMin, int repeatMax) => new()
    {
        Spell = Bolt, Cast = CombatCast.Timed, Target = CombatTarget.Victim, FirstMin = firstMin, FirstMax = firstMax, RepeatMin = repeatMin, RepeatMax = repeatMax
    };

    private CreatureVerification Verify() => CreatureVerifier.Verify(script, fights, null, spells, emotes);

    [TestCase(false, VerificationResult.NotSeen)]
    [TestCase(true, VerificationResult.Plausible)]
    public void ACastWhichOnlyBeganIsNotUnseen(bool began, VerificationResult expected)
    {
        for (var i = 0; i < 6; ++i)
            Fought(Bolt, [3000]);
        Casts(Timed(3000, 3000, 10000, 10000) with { Spell = Shield });
        if (began)
            fights.BegunCasts.Add(Shield, 11);

        var check = Verify().Checks.Single(c => c.Place.Part == ScriptPart.Event);

        Assert.That(check.Result, Is.EqualTo(expected), check.Why);
    }

    [TestCase(5000, VerificationResult.Differs, Description = "an event of the range does not wait")]
    [TestCase(0, VerificationResult.Confirmed)]
    public void WhatComesLaterInEachFightIsNoEventOfTheRange(int first, VerificationResult result)
    {
        Fought(Bolt, [first, first + 12000], [first + 2000, first + 14000], [first + 1000, first + 13000]);
        Casts(new CombatSpell { Spell = Bolt, Cast = CombatCast.Range, Target = CombatTarget.Victim, RangeMax = 5, RepeatMin = 11000, RepeatMax = 13000 });
        Assert.That(Verify().Checks.Single().Result, Is.EqualTo(result), Verify().Checks.Single().Why);
    }

    [Test]
    public void ACastWhenTheClientIsToldOfTheOnlyFightTellsNoFirstTime()
    {
        Fought(Bolt, [0]);
        Casts(Timed(2000, 9000, 14000, 25000));
        Assert.That(Verify().Checks.Single().Result, Is.EqualTo(VerificationResult.CantTell), Verify().Checks.Single().Why);
    }

    [TestCase(CombatTarget.Friend, VerificationResult.Confirmed)]
    [TestCase(CombatTarget.Self, VerificationResult.Differs)]
    [TestCase(CombatTarget.Victim, VerificationResult.Differs)]
    public void TheEventOfAFriendCastsOnTheFriend(CombatTarget target, VerificationResult result)
    {
        Fought(Bolt, [3000], [4000]);
        Casts(new CombatSpell { Spell = Bolt, Cast = CombatCast.HurtFriend, Target = target, HealthPct = 50 });
        Assert.That(Verify().Checks.Single().Result, Is.EqualTo(result), Verify().Checks.Single().Why);
    }

    [TestCase(40, VerificationResult.Differs)]
    [TestCase(90, VerificationResult.Confirmed)]
    public void TheEventOfAFriendNeedsItsHealth(int healthPct, VerificationResult result)
    {
        Fought(Bolt, [3000], [4000]);
        fights.Spells[Bolt].HealthOnSelf.AddRange([49, 94]);
        Casts(new CombatSpell { Spell = Bolt, Cast = CombatCast.HurtFriend, Target = CombatTarget.Friend, HealthPct = healthPct });
        Assert.That(Verify().Checks.Single().Result, Is.EqualTo(result), Verify().Checks.Single().Why);
    }

    [Test]
    public void TheEventOfAFriendCanShareItsSpell()
    {
        Fought(Bolt, [3000], [4000]);
        fights.Spells[Bolt].HealthOnSelf.AddRange([49, 94]);
        Casts(new CombatSpell { Spell = Bolt, Cast = CombatCast.HurtFriend, Target = CombatTarget.Friend, HealthPct = 40 });
        script.Casts.Add(new ScriptedCast(new ScriptPlace(ScriptPart.Event, 1), 100, Bolt, null));
        Assert.That(Verify().Checks[0].Result, Is.EqualTo(VerificationResult.CantTell));
    }

    /// <summary>The casts on friends say nothing about the event of its own health, but the script lacks an event for them.</summary>
    [Test]
    public void AHealOfItselfAndOfFriendsIsTwoEvents()
    {
        Fought(Bolt, [3000, 5000], [4000]);
        var own = new CombatObservation { Spell = Bolt, IsHeal = true, OnSelf = 3, Health = { 20, 30, 45 }, First = { 9000, 9000, 9000 } };
        fights.Spells[Bolt].Health.AddRange([20, 30, 45, 90, 95, 96]);
        fights.Spells[Bolt].Sides = new HealSides(own, new CombatObservation { Spell = Bolt, IsHeal = true, OnOthers = 3 });
        Casts(new CombatSpell { Spell = Bolt, Cast = CombatCast.LowHealth, Target = CombatTarget.Self, HealthPct = 50, RepeatMin = 15000, RepeatMax = 20000 });
        var check = Verify();
        Assert.That(check.Checks.Single().Result, Is.EqualTo(VerificationResult.Plausible), Verify().Checks.Single().Why);
        Assert.That(check.Missing.Single().Spell, Is.EqualTo(Bolt));
    }

    [TestCase(false, "Shield", 1)]
    [TestCase(true, "Shield", 0, Description = "the script needs only the first one")]
    [TestCase(false, "Bolt Off-Hand", 0, Description = "a part of the first one")]
    public void ASpellWhichComesWithAnotherOneIsNotForgotten(bool isTriggered, string name, int notes)
    {
        spells.GetName(Bolt).Returns("Bolt");
        spells.GetName(Shield).Returns(name);
        Fought(Bolt, [3000, 9000]);
        Casts(Timed(3000, 3000, 6000, 6000));
        fights.Fights[0].Casts.Add(new FightCast(Shield, 3000, 3000, 100, true));
        fights.FollowingSpells = new Dictionary<uint, uint> { [Shield] = Bolt };
        spells.GetSpellEffectsCount(Bolt).Returns(isTriggered ? 1 : 0);
        spells.GetSpellEffectTriggerSpell(Bolt, 0).Returns(Shield);
        Assert.That(Verify().Notes.Count(n => n.StartsWith("Not in the script")), Is.EqualTo(notes));
    }

    [TestCase(5900, 6000, 100, VerificationResult.Confirmed)]
    [TestCase(2700, 5500, 100, VerificationResult.Differs, Description = "no pause is that short")]
    [TestCase(5900, 7000, 25, VerificationResult.Differs, Description = "each timer had luck")]
    [TestCase(2900, 3500, 50, VerificationResult.Confirmed, Description = "each second one had luck")]
    public void ManyPausesTellTheTimerAndItsChance(int repeatMin, int repeatMax, int chance, VerificationResult result)
    {
        Fought(Bolt, [2000, 8100, 14200, 20300, 26400, 32500, 38600, 44700, 50800, 56900, 63000, 69100]);
        Casts(Timed(1500, 2500, repeatMin, repeatMax), chance);
        Assert.That(Verify().Checks.Single().Result, Is.EqualTo(result), Verify().Checks.Single().Why);
    }

    [TestCase(23000, 100, VerificationResult.Differs)]
    [TestCase(23000, 30, VerificationResult.Plausible, Description = "the timer can have had no luck")]
    [TestCase(6000, 100, VerificationResult.CantTell, Description = "it can have been busy")]
    public void OneCastFarTooLateIsNotOfTheTimer(int first, int chance, VerificationResult result)
    {
        Fought(Bolt, [first]);
        Casts(Timed(0, 1000, 60000, 60000), chance);
        Assert.That(Verify().Checks.Single().Result, Is.EqualTo(result), Verify().Checks.Single().Why);
    }

    [Test]
    public void ADraftTellsWhatNobodyKnows()
    {
        Fought(Bolt, [3000]);
        Casts(Timed(3000, 4000, 9000, 60000));
        script.Casts.Add(new ScriptedCast(new ScriptPlace(ScriptPart.Event, 1), 100, Shield, Timed(0, 60000, 0, 0) with { Spell = Shield }));
        var doubts = Verify().OnlyDoubts().Checks;
        Assert.That(doubts.Select(c => c.Result), Is.EqualTo(new[] { VerificationResult.Plausible, VerificationResult.CantTell }));
        Assert.That(doubts.Select(c => c.Why), Is.All.Not.Null);
    }

    [TestCase(false, VerificationResult.Differs)]
    [TestCase(true, VerificationResult.CantTell)]
    public void OnlySomeOfTheSpawnsAreSummoned(bool isOnlyForSummons, VerificationResult result)
    {
        const string text = "Fresh meat!";
        script.Lines.Add(new ScriptedLine(new ScriptPlace(ScriptPart.Event, 0), 100, CombatCast.Spawn, [text]));
        fights.Lines = [new CombatLine(CombatCast.Spawn, 20, 0, new SceneStep { Kind = SceneStepKind.Talk, Entry = Entry, Time = 0, Text = text }) { Occasions = 5, Times = 1 }];
        if (isOnlyForSummons)
            script.SummonEvents.Add(0);
        Assert.That(Verify().Checks.Single().Result, Is.EqualTo(result), Verify().Checks.Single().Why);
    }

    [TestCase(false, VerificationResult.NotSeen)]
    [TestCase(true, VerificationResult.CantTell)]
    public void AnEventWithConditionsCanBeOff(bool isConditional, VerificationResult result)
    {
        for (int i = 0; i < 4; ++i)
            fights.Fights.Add(new Fight { Guid = "c", FirstPacket = 1, StartMs = 0, SeenFromMs = 0, EndMs = FightLength });
        Casts(new CombatSpell { Spell = Bolt, Cast = CombatCast.Aggro, Target = CombatTarget.Self });
        if (isConditional)
            script.ConditionalEvents.Add(0);
        Assert.That(Verify().Checks.Single().Result, Is.EqualTo(result), Verify().Checks.Single().Why);
    }

    [TestCase(2000, VerificationResult.NotSeen)]
    [TestCase(100, VerificationResult.CantTell, Description = "it died at once")]
    public void AShortFightIsEnoughForItsOpening(int length, VerificationResult result)
    {
        for (int i = 0; i < 4; ++i)
            fights.Fights.Add(new Fight { Guid = "c", FirstPacket = 1, StartMs = 0, SeenFromMs = 0, EndMs = length });
        Casts(new CombatSpell { Spell = Bolt, Cast = CombatCast.Aggro, Target = CombatTarget.Self });
        Assert.That(Verify().Checks.Single().Result, Is.EqualTo(result), Verify().Checks.Single().Why);
    }

    [TestCase(CombatTarget.Victim, 1, 3, VerificationResult.Differs)]
    [TestCase(CombatTarget.Victim, 9, 1, VerificationResult.Confirmed)]
    [TestCase(CombatTarget.RandomEnemy, 1, 3, VerificationResult.Confirmed)]
    [TestCase(CombatTarget.RandomEnemy, 6, 0, VerificationResult.Differs)]
    [TestCase(CombatTarget.RandomEnemy, 40, 1, VerificationResult.Differs, Description = "one new victim")]
    [TestCase(CombatTarget.RandomEnemyButVictim, 3, 0, VerificationResult.Differs)]
    public void AnotherEnemyThanTheVictimIsARandomOne(CombatTarget target, int onVictim, int onOther, VerificationResult result)
    {
        Fought(Bolt, [3000], [4000], [3500]);
        var seen = fights.Spells[Bolt];
        (seen.OnVictim, seen.OnVictimOfSeveral, seen.OnOtherEnemy) = (onVictim, onVictim, onOther);
        Casts(Timed(3000, 4000, 0, 0) with { Target = target });
        Assert.That(Verify().Checks.Single().Result, Is.EqualTo(result), Verify().Checks.Single().Why);
    }

    [TestCase(13600, true)]
    [TestCase(10000, false)]
    public void OneShorterPauseTellsThatTheTimerIsTooLong(int repeatMin, bool hasHint)
    {
        Fought(Bolt, [3000, 13900]);
        Casts(Timed(3000, 4000, repeatMin, 14500));
        var check = Verify().Checks.Single();
        Assert.That((check.Result, check.Why?.Contains("never early") == true), Is.EqualTo((VerificationResult.Plausible, hasHint)));
    }

    [TestCase(49000, VerificationResult.CantTell)]
    [TestCase(24000, VerificationResult.Plausible)]
    public void ARangeEventWhichCameMuchLaterAgainIsNotCalledRight(int second, VerificationResult result)
    {
        Fought(Bolt, [2000, second]);
        Casts(Timed(0, 0, 20000, 25000) with { Cast = CombatCast.Range, RangeMax = 5 });
        Assert.That(Verify().Checks.Single().Result, Is.EqualTo(result), Verify().Checks.Single().Why);
    }

    [TestCase(600000, true)]
    [TestCase(20000, false)]
    public void ATimerWhichIsMuchWiderIsWorthALook(int repeatMax, bool hasHint)
    {
        Fought(Bolt, [3000, 13000]);
        Casts(Timed(3000, 4000, 9000, repeatMax));
        var check = Verify().Checks.Single();
        Assert.That((check.Result, check.Why?.Contains("too wide") == true), Is.EqualTo((VerificationResult.Plausible, hasHint)));
    }

    [TestCase(0, VerificationResult.Differs)]
    [TestCase(5, VerificationResult.CantTell)]
    public void AVictimCanBeTooCloseForTheNextCast(int rangeMin, VerificationResult result)
    {
        Fought(Bolt, [3000]);
        fights.Spells[Bolt].LongestWithout = fights.Spells[Bolt].LongestWhileCasting = FightLength - 3000;
        Casts(new CombatSpell { Spell = Bolt, Cast = CombatCast.Range, Target = CombatTarget.Victim, RangeMin = rangeMin, RangeMax = 30, RepeatMin = 2300, RepeatMax = 5000 });
        Assert.That(Verify().Checks.Single().Result, Is.EqualTo(result), Verify().Checks.Single().Why);
    }

    [TestCase(5, 4, VerificationResult.Differs)]
    [TestCase(5, 1, VerificationResult.Confirmed)]
    [TestCase(0, 4, VerificationResult.Confirmed)]
    public void ACastInMeleeWaitsForNoDistance(int rangeMin, int inMelee, VerificationResult result)
    {
        Fought(Bolt, [1000, 11000], [1000, 11000], [1000, 11000], [1000, 11000]);
        fights.Spells[Bolt].OnOthers = 4;
        fights.Spells[Bolt].InMelee = inMelee;
        Casts(new CombatSpell { Spell = Bolt, Cast = CombatCast.Range, Target = CombatTarget.Victim, RangeMin = rangeMin, RangeMax = 30, RepeatMin = 10000, RepeatMax = 11000 });
        Assert.That(Verify().Checks.Single().Result, Is.EqualTo(result), Verify().Checks.Single().Why);
    }

    /// <summary>The event tells no moment, but the sniff does.</summary>
    [TestCase(1, VerificationResult.CantTell)]
    [TestCase(5, VerificationResult.Differs)]
    public void ALineOfTheBeginningIsNotRightAtAnyTime(int times, VerificationResult result)
    {
        fights.Lines = [new CombatLine(CombatCast.Aggro, 100, 0, new SceneStep { Kind = SceneStepKind.Talk, Entry = Entry, Time = 0, Text = "Die!" })];
        fights.Said["Die!"] = times;
        script.Lines.Add(new ScriptedLine(new ScriptPlace(ScriptPart.Event, 0), 100, null, ["Die!"]));
        Assert.That(Verify().Checks.Single().Result, Is.EqualTo(result), Verify().Checks.Single().Why);
    }

    [TestCase(0, VerificationResult.Confirmed)]
    [TestCase(50, VerificationResult.Differs)]
    public void TheHealthIsNotLessThanTheRange(int healthMin, VerificationResult result)
    {
        Fought(Bolt, [3000], [3000]);
        fights.Spells[Bolt].Health.AddRange([1, 0]);
        Casts(new CombatSpell { Spell = Bolt, Cast = CombatCast.LowHealth, Target = CombatTarget.Victim, HealthPct = 80, HealthMinPct = healthMin });
        Assert.That(Verify().Checks.Single().Result, Is.EqualTo(result), Verify().Checks.Single().Why);
    }

    [TestCase(24, 60, VerificationResult.Differs)]
    [TestCase(24, 40, VerificationResult.Confirmed)]
    public void ManyCastsAtMuchLessHealthAreAnotherEvent(int highest, int healthPct, VerificationResult result)
    {
        Fought(Bolt, [3000], [4000], [5000], [6000], [7000]);
        fights.Spells[Bolt].Health.AddRange([18, 19, 21, 22, highest]);
        Casts(new CombatSpell { Spell = Bolt, Cast = CombatCast.LowHealth, Target = CombatTarget.Victim, HealthPct = healthPct });
        Assert.That(Verify().Checks.Single().Result, Is.EqualTo(result), Verify().Checks.Single().Why);
    }

    [TestCase(true, VerificationResult.Confirmed)]
    [TestCase(false, VerificationResult.NotSeen)]
    public void ACastOfTheSpawnLeavesOnlyItsAura(bool hasAura, VerificationResult result)
    {
        fights.Spawns = 5;
        if (hasAura)
            fights.SpawnAuras.Add(Bolt, 1);
        Casts(new CombatSpell { Spell = Bolt, Cast = CombatCast.Spawn, Target = CombatTarget.Self });
        Assert.That(Verify().Checks.Single().Result, Is.EqualTo(result), Verify().Checks.Single().Why);
    }

    [TestCase(4, 1, VerificationResult.Differs)]
    [TestCase(4, 50, VerificationResult.Confirmed, Description = "it can be luck")]
    [TestCase(1, 1, VerificationResult.Plausible, Description = "one fight can be luck")]
    public void TheTimeAfterTheLastCastTellsTheChance(int count, int chance, VerificationResult result)
    {
        // more than one timer after the first cast, and then the fight goes on
        Fought(Bolt, [.. Enumerable.Repeat(new[] { 3000, 16000 }, count)]);
        Casts(Timed(3000, 3000, 3000, 12000), chance);
        Assert.That(Verify().Checks.Single().Result, Is.EqualTo(result), Verify().Checks.Single().Why);
    }

    [TestCase(null, 0, 1, Description = "an aura of the addon")]
    [TestCase(77u, 1, 0, Description = "a beam needs a script")]
    public void AChannelOnItselfIsNotMissingInTheScript(uint? target, int missing, int notes)
    {
        var record = new AmbientRecord { Entry = Entry, EndlessChannels = [new EndlessChannel(Bolt, target, ["c"], 0, 2, 3, null, 60000, [5])] };
        var result = CreatureVerifier.Verify(script, fights, record, spells, emotes);
        Assert.That((result.Missing.Count, result.Notes.Count(n => n.StartsWith("Keeps up the channel"))), Is.EqualTo((missing, notes)));
    }

    [TestCase(false, 1)]
    [TestCase(true, 0)]
    public void ARareLineOutsideOfFightsIsTold(bool isScripted, int notes)
    {
        const string text = "Onward!";
        var seen = new AmbientObservation { Count = 1 };
        seen.AddLine(new SniffEvent { Type = SniffEventType.Chat, Text = text, Guid = "c" }, null);
        if (isScripted)
            script.Lines.Add(new ScriptedLine(new ScriptPlace(ScriptPart.Event, 0), 100, null, [text]));
        var record = new AmbientRecord { Entry = Entry, Actions = { [AmbientKey.Lines] = seen } };
        Assert.That(CreatureVerifier.Verify(script, fights, record, spells, emotes).Notes.Count(n => n.StartsWith("Also says")), Is.EqualTo(notes));
    }

    [TestCase(5, false, 1)]
    [TestCase(4, false, 0, Description = "not each time")]
    [TestCase(5, true, 0, Description = "the script gives it")]
    public void AnAuraOfEachSpawnNeedsAScript(int spawnsWithIt, bool isScripted, int notes)
    {
        spells.GetSpellDuration(Bolt).Returns(System.TimeSpan.MaxValue);
        spells.GetSpellEffectsCount(Bolt).Returns(1);
        spells.GetSpellEffectType(Bolt, 0).Returns(SpellEffectType.ApplyAura);
        fights.Spawns = 5;
        for (int i = 0; i < spawnsWithIt; ++i)
            fights.SpawnAuras.Add(Bolt, i);
        if (isScripted)
            script.Auras.Add(Bolt);
        Assert.That(Verify().Notes.Count(n => n.Contains("each time when it spawns")), Is.EqualTo(notes));
    }

    [Test]
    public void ACastTimeIsNotTriggered()
    {
        Fought(Bolt, [3000]);
        fights.Spells[Bolt].WithBar = 1;
        Casts(Timed(2000, 4000, 0, 0) with { IsTriggered = true });
        Assert.That(Verify().Checks.Single().Faults, Is.EqualTo(ScriptFaults.CastFlags));
    }

    [Test]
    public void LateFirstCastsAndFightsWithoutOneCountTogether()
    {
        Fought(Bolt, [20600], [], []);
        fights.Spells[Bolt].WholeWithoutMs.AddRange([13000, 14000]);
        Casts(Timed(7500, 8000, 0, 0));
        Assert.That(Verify().Checks.Single().Result, Is.EqualTo(VerificationResult.Differs));
    }

    /// <summary>The spell of heroic dungeons is not the one of the event.</summary>
    [TestCase(DungeonModes.Heroic, DungeonModes.Normal, VerificationResult.CantTell)]
    [TestCase(DungeonModes.Heroic, DungeonModes.Heroic, VerificationResult.NotSeen)]
    [TestCase(DungeonModes.Heroic, DungeonModes.Normal | DungeonModes.Heroic, VerificationResult.NotSeen)]
    [TestCase(null, DungeonModes.Normal, VerificationResult.NotSeen)]
    public void OnlyTheEventsOfTheDifficultyHadToRun(DungeonModes? seen, DungeonModes scripted, VerificationResult result)
    {
        for (int i = 0; i < 5; ++i)
            fights.Fights.Add(new Fight { Guid = "c", FirstPacket = 1, StartMs = 0, SeenFromMs = 0, EndMs = FightLength, Mode = seen });
        Casts(Timed(2000, 3000, 5000, 6000));
        script.EventModes[0] = scripted;
        Assert.That(Verify().Checks.Single().Result, Is.EqualTo(result), Verify().Checks.Single().Why);
    }

    [TestCase(15000, 20000, VerificationResult.Confirmed)]
    [TestCase(60000, 70000, VerificationResult.Differs)]
    public void ThePausesOfLinesAreCompared(int repeatMin, int repeatMax, VerificationResult result)
    {
        fights.Lines = [new CombatLine(CombatCast.Timed, 100, 0, new SceneStep { Kind = SceneStepKind.Talk, Entry = Entry, Time = 0, Text = "Die!" }) { Timer = new LineTimer([8000], [16000, 17000, 18000]) }];
        script.Lines.Add(new ScriptedLine(new ScriptPlace(ScriptPart.Event, 0), 100, null, ["Die!"]) { RepeatInFights = new TimeRange(repeatMin, repeatMax) });
        Assert.That(Verify().Checks.Single().Result, Is.EqualTo(result), Verify().Checks.Single().Why);
    }

    [TestCase(13.5f, 4000, VerificationResult.Differs)]
    [TestCase(13.5f, 9500, VerificationResult.Confirmed, Description = "the script had no time to notice it")]
    [TestCase(19.5f, 4000, VerificationResult.Confirmed, Description = "the client rounds")]
    public void ALineOfTheHealthComesAsSoonAsItIsSoLow(float before, int at, VerificationResult result)
    {
        var fight = new Fight { Guid = "c", FirstPacket = 1, StartMs = 0, SeenFromMs = 0, EndMs = 30000 };
        fight.Health.Add(new FightHealth(at, before));
        fight.Lines.Add(new SniffEvent { Type = SniffEventType.Chat, TimeMs = 10000, Packet = 5, Text = "Enough!", HealthPct = 0.4f });
        fights.Fights.Add(fight);
        fights.Said["Enough!"] = 1;
        script.Lines.Add(new ScriptedLine(new ScriptPlace(ScriptPart.Event, 0), 100, null, ["Enough!"]) { Health = new HealthRange(0, 20) });
        Assert.That(Verify().Checks.Single().Result, Is.EqualTo(result), Verify().Checks.Single().Why);
    }

    [TestCase(30, VerificationResult.Confirmed)]
    [TestCase(10, VerificationResult.Differs)]
    public void ALineOfTheHealthIsSaidAtThisHealth(int healthMax, VerificationResult result)
    {
        var fight = new Fight { Guid = "c", FirstPacket = 1, StartMs = 0, SeenFromMs = 0, EndMs = FightLength };
        fight.Lines.Add(new SniffEvent { Type = SniffEventType.Chat, TimeMs = 5000, Packet = 5, Text = "Die!", HealthPct = 28 });
        fights.Fights.Add(fight);
        fights.Said["Die!"] = 1;
        script.Lines.Add(new ScriptedLine(new ScriptPlace(ScriptPart.Event, 0), 100, null, ["Die!"]) { Health = new HealthRange(0, healthMax) });
        Assert.That(Verify().Checks.Single().Result, Is.EqualTo(result), Verify().Checks.Single().Why);
    }

    [TestCase(4000, VerificationResult.Confirmed, Description = "the potion of the same event healed it")]
    [TestCase(500, VerificationResult.Differs)]
    public void ALineCanComeAfterTheHeal(int lowAt, VerificationResult result)
    {
        var fight = new Fight { Guid = "c", FirstPacket = 1, StartMs = 0, SeenFromMs = 0, EndMs = FightLength };
        fight.Health.Add(new FightHealth(lowAt, 30));
        fight.Lines.Add(new SniffEvent { Type = SniffEventType.Chat, TimeMs = 5000, Packet = 5, Text = "Die!", HealthPct = 36 });
        fights.Fights.Add(fight);
        fights.Said["Die!"] = 1;
        script.Lines.Add(new ScriptedLine(new ScriptPlace(ScriptPart.Event, 0), 100, null, ["Die!"]) { Health = new HealthRange(0, 30) });
        Assert.That(Verify().Checks.Single().Result, Is.EqualTo(result), Verify().Checks.Single().Why);
    }

    [Test]
    public void ACastInAFightIsNoneOutsideOfFights()
    {
        Fought(Bolt, [3000, 13000]);
        foreach (var packet in new[] { 3000, 13000 })
            fights.AllCasts.Add(Bolt, packet);
        script.Ambient.Add(new ScriptedAmbient(new ScriptPlace(ScriptPart.Event, 0), new AmbientAction { Kind = AmbientKind.Spell, Spell = Bolt, RepeatMin = 5000, RepeatMax = 8000 }, true));
        Assert.That(Verify().Checks.Single().Result, Is.EqualTo(VerificationResult.Differs));
    }

    [TestCase(20, VerificationResult.CantTell)]
    [TestCase(21, VerificationResult.Differs)]
    public void TheNamedTargetIsCompared(int named, VerificationResult result)
    {
        const uint Hit = 20;
        Fought(Bolt, [3000, 13000]);
        fights.Spells[Bolt].OnCreatures = fights.Spells[Bolt].OnOthers;
        fights.TargetEntries[Bolt] = [Hit];
        script.Casts.Add(new ScriptedCast(new ScriptPlace(ScriptPart.Event, 0), 100, Bolt, null, false) { OnCreature = (uint)named });
        Assert.That(Verify().Checks.Single().Result, Is.EqualTo(result), Verify().Checks.Single().Why);
    }

    [Test]
    public void ALineSaidByTwoEventsIsTold()
    {
        for (int i = 0; i < 2; ++i)
            script.Lines.Add(new ScriptedLine(new ScriptPlace(ScriptPart.Event, i), 100, CombatCast.Aggro, ["Die!"]));
        Assert.That(Verify().Checks.Count(c => c.Why?.Contains("said twice") == true), Is.EqualTo(1));
    }

    [Test]
    public void TwoTimersOfOneSpellAreTooMany()
    {
        Fought(Bolt, [3000, 13000, 24000], [4000, 15000, 25000]);
        Casts(Timed(3000, 4000, 10000, 11000));
        script.Casts.Add(new ScriptedCast(new ScriptPlace(ScriptPart.Event, 1), 100, Bolt, Timed(3000, 4000, 10000, 11000) with { Target = CombatTarget.Self }));
        Assert.That(Verify().Checks.Count(c => c.Result == VerificationResult.Differs && c.Why!.Contains("together")), Is.EqualTo(1));
    }

    [TestCase(5000, VerificationResult.CantTell)]
    [TestCase(60000, VerificationResult.Differs)]
    public void ATimerInAPhaseIsNotFaster(int repeatMin, VerificationResult result)
    {
        Fought(Bolt, [3000, 13000, 24000], [4000, 15000, 25000]);
        script.Casts.Add(new ScriptedCast(new ScriptPlace(ScriptPart.Event, 0), 100, Bolt, null) { InPhase = Timed(1000, 2000, repeatMin, repeatMin + 1000) });
        Assert.That(Verify().Checks.Single().Result, Is.EqualTo(result), Verify().Checks.Single().Why);
    }

    [Test]
    public void TheSameTimesAreConfirmed()
    {
        Fought(Bolt, [3000, 13000, 24000], [4000, 15000, 25000]);
        Casts(Timed(3000, 4000, 10000, 11000));
        var result = Verify();
        Assert.That(result.Checks.Single().Result, Is.EqualTo(VerificationResult.Confirmed));
        Assert.That(result.Score, Is.EqualTo(100));
        Assert.That(result.HasProblems, Is.False);
    }

    [Test]
    public void WhatOnlyAnAuraCastsIsTold()
    {
        Fought(Shield, [], [], [], []);
        fights.TriggeredCasts.Add(Bolt, 11, 12);
        Casts(Timed(3000, 4000, 10000, 11000));
        var check = Verify().Checks.Single();
        Assert.That((check.Result, check.Packets), Is.EqualTo((VerificationResult.NotSeen, new[] { 11, 12 })));
        Assert.That(check.Why, Does.Contain("cast 2 times"));
    }

    [TestCase(3, VerificationResult.Confirmed)]
    [TestCase(9, VerificationResult.Differs)]
    public void ACastOfFewBeginningsNeedsAChance(int without, VerificationResult expected)
    {
        Fought(Bolt, [0], [0], [0], [0]);
        fights.Spells[Bolt].WholeFightsWith = 4;
        fights.Spells[Bolt].WholeWithoutMs.AddRange(Enumerable.Repeat(FightLength, without));
        Casts(new CombatSpell { Spell = Bolt, Cast = CombatCast.Aggro, Target = CombatTarget.Victim });
        Assert.That(Verify().Checks.Single().Result, Is.EqualTo(expected));
    }

    [TestCase(4600, VerificationResult.Plausible)]
    [TestCase(12000, VerificationResult.Differs)]
    [TestCase(-4600, VerificationResult.Differs)]
    public void TheSpellsOfAListHaveTheirPause(int pause, VerificationResult expected)
    {
        var record = new AmbientRecord { Entry = Entry, Actions = { [AmbientKey.Of(Bolt)] = new AmbientObservation { Count = 4 }, [AmbientKey.Of(Shield)] = new AmbientObservation { Count = 4 } } };
        record.Pauses[(Bolt, AmbientKey.Of(Shield))] = [4500, 4600, 4550, 4500];
        void Add(uint spell, int atMs) =>
            script.Ambient.Add(new ScriptedAmbient(new ScriptPlace(ScriptPart.Event, 0), new AmbientAction { Kind = AmbientKind.Spell, Spell = spell, RepeatMin = 5000, RepeatMax = 6000 }, true) { AtMs = atMs });
        Add(Bolt, 5000);
        Add(Shield, 5000 + pause);
        var checks = CreatureVerifier.Verify(script, fights, record, spells, emotes).Checks;
        Assert.That(checks.Select(c => c.Result), Is.EqualTo(new[] { VerificationResult.Plausible, expected }));
    }

    [TestCase(Bolt, VerificationResult.Confirmed)]
    [TestCase(Shield, VerificationResult.Differs)]
    public void AnEmoteComesWithTheHitOfItsSpell(uint awaited, VerificationResult expected)
    {
        var record = new AmbientRecord { Entry = Entry, EmotesOfHits = new EmoteAnswer(Bolt, 9, 10, new AmbientObservation { Count = 9, Emotes = { [43] = 9 } }) };
        script.EmotesOfHits.Add(new ScriptedEmoteAnswer(new ScriptPlace(ScriptPart.Event, 0), awaited, [43]));
        var report = CreatureVerifier.Verify(script, fights, record, spells, emotes);
        Assert.That((report.Checks.Single().Result, report.Missing.Count), Is.EqualTo((expected, 0)));
    }

    [TestCase(10000, VerificationResult.Confirmed)]
    [TestCase(null, VerificationResult.Differs, Description = "two actions of the timer itself")]
    public void AListCanCastTheSameTwiceInARound(int? secondAtMs, VerificationResult expected)
    {
        var seen = new AmbientObservation { Count = 7 };
        seen.Intervals.AddRange([10000, 20000, 10100, 20050, 10000, 20000]);
        foreach (var atMs in new int?[] { 0, secondAtMs })
            script.Ambient.Add(new ScriptedAmbient(new ScriptPlace(ScriptPart.Event, 0), new AmbientAction { Kind = AmbientKind.Spell, Spell = Bolt, RepeatMin = 30000, RepeatMax = 30000 }, true) { AtMs = atMs });
        var checks = CreatureVerifier.Verify(script, fights, new AmbientRecord { Entry = Entry, Actions = { [AmbientKey.Of(Bolt)] = seen } }, spells, emotes).Checks;
        Assert.That(checks.Select(c => c.Result), Is.All.EqualTo(expected));
    }

    [TestCase(AmbientKind.Spell, 9000, VerificationResult.Plausible)]
    [TestCase(AmbientKind.Spell, 600000, VerificationResult.Differs)]
    [TestCase(AmbientKind.Lines, 600000, VerificationResult.Plausible, Description = "the player can be too far away to hear it")]
    public void WhatIsSeenOnceIsNoTimer(AmbientKind kind, int silence, VerificationResult expected)
    {
        var seen = new AmbientObservation { Count = 2 };
        seen.AddLine(new SniffEvent { Type = SniffEventType.Chat, Text = "Onward!" }, null);
        seen.SilentAfter.Add(silence);
        var action = kind == AmbientKind.Lines ? ScriptedAmbient.Saying(["Onward!"], 5000, 6000) : new AmbientAction { Kind = kind, Spell = Bolt, RepeatMin = 5000, RepeatMax = 6000 };
        script.Ambient.Add(new ScriptedAmbient(new ScriptPlace(ScriptPart.Event, 0), action, true));
        var check = CreatureVerifier.Verify(script, fights, new AmbientRecord { Entry = Entry, Actions = { [new AmbientKey(kind, action.Spell)] = seen } }, spells, emotes).Checks.Single();
        Assert.That(check.Result, Is.EqualTo(expected));
        Assert.That(check.Why, Is.Not.Null);
    }

    [Test]
    public void AnAuraOfTheScriptCastsAgainAndAgain()
    {
        var seen = new AmbientObservation { Count = 5 };
        seen.Intervals.AddRange([5000, 6000, 5500, 5500]);
        script.Auras.Add(Shield);
        spells.Exists(Bolt).Returns(true);
        spells.Exists(Shield).Returns(true);
        spells.GetSpellEffectsCount(Shield).Returns(1);
        spells.GetSpellEffectTriggerSpell(Shield, 0).Returns(Bolt);
        spells.GetSpellAuraType(Shield, 0).Returns(SpellAuraType.PeriodicTriggerSpell);
        Assert.That(CreatureVerifier.Verify(script, fights, new AmbientRecord { Entry = Entry, Actions = { [AmbientKey.Of(Bolt)] = seen } }, spells, emotes).Missing, Is.Empty);
    }

    [Test]
    public void ATimerOfFightsDoesNotCastOutsideOfThem()
    {
        var seen = new AmbientObservation { Count = 5 };
        seen.Intervals.AddRange([5000, 6000, 5500, 5500]);
        CastsOf(0, Timed(1000, 2000, 5000, 6000));
        spells.Exists(Bolt).Returns(true);
        Assert.That(CreatureVerifier.Verify(script, fights, new AmbientRecord { Entry = Entry, Actions = { [AmbientKey.Of(Bolt)] = seen } }, spells, emotes).Missing.Single().Spell, Is.EqualTo(Bolt));
    }

    [TestCase(Shield, 1000, VerificationResult.Confirmed)]
    [TestCase(Shield, 9000, VerificationResult.Differs)]
    [TestCase(99u, 1000, VerificationResult.Differs)]
    [TestCase(null, 0, null)]
    public void TheAnswerToAHitIsCompared(uint? hit, int afterMs, VerificationResult? expected)
    {
        var seen = new AmbientObservation { Count = 4 };
        var record = new AmbientRecord { Entry = Entry, Answers = new Dictionary<uint, AmbientAnswer> { [Bolt] = new(new SpellReaction(Bolt, Shield, new TimeRange(900, 1300), 4, HitSource.Creature, 4, 4), seen) } };
        spells.Exists(Bolt).Returns(true);
        if (hit is { } by)
            script.Casts.Add(new ScriptedCast(new ScriptPlace(ScriptPart.Event, 0), 100, Bolt, null) { Answers = new SpellAnswer(by, new TimeRange(afterMs, afterMs)) });
        var verification = CreatureVerifier.Verify(script, fights, record, spells, emotes);
        Assert.That(verification.Checks.SingleOrDefault()?.Result, Is.EqualTo(expected));
        Assert.That(verification.Missing, Has.Count.EqualTo(hit == null ? 1 : 0));
    }

    [TestCase(4, false, VerificationResult.Differs)]
    [TestCase(4, true, VerificationResult.CantTell, Description = "the other event can have cast it")]
    [TestCase(1, false, VerificationResult.CantTell)]
    public void AHitWhichNeverCameMakesNothingCast(int casts, bool hasOtherEvent, VerificationResult expected)
    {
        for (int i = 1; i <= casts; ++i)
            fights.AllCasts.Add(Bolt, i);
        spells.Exists(Arg.Any<uint>()).Returns(true);
        script.Casts.Add(new ScriptedCast(new ScriptPlace(ScriptPart.Event, 0), 100, Bolt, null) { Answers = new SpellAnswer(Shield, new TimeRange(0, 0)) });
        if (hasOtherEvent)
            script.Casts.Add(new ScriptedCast(new ScriptPlace(ScriptPart.Event, 1), 100, Bolt, null));
        var check = CreatureVerifier.Verify(script, fights, new AmbientRecord { Entry = Entry }, spells, emotes).Checks[0];
        Assert.That(check.Result, Is.EqualTo(expected));
        Assert.That(check.Why, Does.Contain("never hit it"));
    }

    [TestCase(10, 0, Description = "a rare one of many")]
    [TestCase(60, 1)]
    public void ManyEmotesWhichTheScriptLacksAreMissing(int others, int missing)
    {
        var seen = new AmbientObservation { Count = 100 };
        (seen.Emotes[1], seen.Emotes[5]) = (100 - others, others);
        seen.Intervals.AddRange([5000, 5200, 5400, 5600, 5800, 6000]);
        script.Ambient.Add(new ScriptedAmbient(new ScriptPlace(ScriptPart.Event, 0), new AmbientAction { Kind = AmbientKind.Emotes, Emotes = [1], RepeatMin = 5000, RepeatMax = 6000 }, true));
        var result = CreatureVerifier.Verify(script, fights, new AmbientRecord { Entry = Entry, Actions = { [AmbientKey.Emotes] = seen } }, spells, emotes);
        Assert.That(result.Missing.Count, Is.EqualTo(missing));
    }

    [Test]
    public void EmotesWhichTheScriptLacksAreNamed()
    {
        var seen = new AmbientObservation { Count = 9 };
        (seen.Emotes[1], seen.Emotes[5], seen.Emotes[6]) = (3, 3, 3);
        script.Ambient.Add(new ScriptedAmbient(new ScriptPlace(ScriptPart.Event, 0), new AmbientAction { Kind = AmbientKind.Emotes, Emotes = [1], RepeatMin = 5000, RepeatMax = 6000 }, true));
        script.Ambient.Add(new ScriptedAmbient(new ScriptPlace(ScriptPart.Event, 1), new AmbientAction { Kind = AmbientKind.Emotes, Emotes = [5], RepeatMin = 5000, RepeatMax = 6000 }, true));
        var first = CreatureVerifier.Verify(script, fights, new AmbientRecord { Entry = Entry, Actions = { [AmbientKey.Emotes] = seen } }, spells, emotes).Checks[0];
        Assert.That(first.Result, Is.EqualTo(VerificationResult.Confirmed));
        Assert.That(first.Why, Does.Contain("plays the emotes 5, 6 (nothing in the script plays 6)"));
    }

    [TestCase(9u, false, VerificationResult.Confirmed)]
    [TestCase(10u, false, VerificationResult.Differs)]
    [TestCase(null, false, VerificationResult.Confirmed)]
    [TestCase(null, true, VerificationResult.Differs)]
    public void TheTargetOutsideOfFightsIsCompared(uint? target, bool needsTarget, VerificationResult expected)
    {
        var seen = new AmbientObservation { Count = 4 };
        seen.Intervals.AddRange([5000, 6000, 5500]);
        seen.TargetEntries[9] = 4;
        var record = new AmbientRecord { Entry = Entry, Actions = { [AmbientKey.Of(Bolt)] = seen } };
        if (needsTarget)
        {
            spells.Exists(Bolt).Returns(true);
            spells.GetSpellEffectsCount(Bolt).Returns(1);
            spells.GetSpellEffectTargetType(Bolt, 0).Returns((SpellTarget.UnitTargetAny, SpellTarget.NoTarget));
        }
        script.Ambient.Add(new ScriptedAmbient(new ScriptPlace(ScriptPart.Event, 0), new AmbientAction { Kind = AmbientKind.Spell, Spell = Bolt, TargetEntry = target, RepeatMin = 5000, RepeatMax = 6000 }, true) { KnowsTarget = true });
        Assert.That(CreatureVerifier.Verify(script, fights, record, spells, emotes).Checks.Single().Result, Is.EqualTo(expected));
    }

    [TestCase(true)]
    [TestCase(false)]
    public void WhatItDoesAtItsStopsIsOfThePath(bool hasTimer)
    {
        var seen = new AmbientObservation { Count = 4, OnSelf = 4 };
        seen.Intervals.AddRange([5000, 6000, 5500]);
        var record = new AmbientRecord { Entry = Entry, Actions = { [AmbientKey.Of(Bolt)] = seen }, SpellsOfArrivals = new HashSet<uint> { Bolt } };
        seen.Packets.Add(12);
        if (hasTimer)
            script.Ambient.Add(new ScriptedAmbient(new ScriptPlace(ScriptPart.Event, 0), new AmbientAction { Kind = AmbientKind.Spell, Spell = Bolt, RepeatMin = 5000, RepeatMax = 6000 }, true) { IsRegular = true });
        var verification = CreatureVerifier.Verify(script, fights, record, spells, emotes);
        Assert.That(verification.Checks.Select(c => c.Result), Is.EqualTo(hasTimer ? new[] { VerificationResult.Differs } : []));
        Assert.That(verification.Missing, Is.Null.Or.Empty);
    }

    [TestCase(null, VerificationResult.Differs)]
    [TestCase(9u, VerificationResult.Confirmed, Description = "whom it hit there only stood in the way")]
    public void WhatLandsFarAwayIsNotCastOnItself(uint? target, VerificationResult expected)
    {
        var seen = new AmbientObservation { Count = 4, OnSelf = 4, AimedYards = { 80, 100, 162, 90 }, TargetEntries = { [10] = 1 } };
        seen.Intervals.AddRange([5000, 6000, 5500]);
        var record = new AmbientRecord { Entry = Entry, Actions = { [AmbientKey.Of(Bolt)] = seen } };
        spells.Exists(Bolt).Returns(true);
        spells.GetSpellEffectsCount(Bolt).Returns(1);
        spells.GetSpellEffectTargetType(Bolt, 0).Returns((SpellTarget.DestDest, SpellTarget.DestDestRandom));
        script.Ambient.Add(new ScriptedAmbient(new ScriptPlace(ScriptPart.Event, 0), new AmbientAction { Kind = AmbientKind.Spell, Spell = Bolt, TargetEntry = target, RepeatMin = 5000, RepeatMax = 6000 }, true) { KnowsTarget = true });
        Assert.That(CreatureVerifier.Verify(script, fights, record, spells, emotes).Checks.Single().Result, Is.EqualTo(expected));
    }

    [TestCase(70000, VerificationResult.CantTell, Description = "one fight tells too little, but it is told")]
    [TestCase(21000, VerificationResult.Plausible)]
    public void OneMuchLaterCastIsNotConfirmed(int first, VerificationResult expected)
    {
        Fought(Bolt, [first]);
        CastsOf(0, Timed(20000, 25000, 200000, 250000));
        Assert.That(Verify().Checks.Single().Result, Is.EqualTo(expected));
    }

    [TestCase(true, VerificationResult.Differs)]
    [TestCase(false, VerificationResult.Confirmed, Description = "one for each difficulty")]
    public void TheSameEventTwiceInOneDifficultyDiffers(bool isSame, VerificationResult expected)
    {
        Fought(Bolt, [3000, 13000, 24000]);
        CastsOf(0, Timed(3000, 4000, 10000, 11000));
        CastsOf(1, Timed(3000, 4000, 10000, 11000));
        script.LimitedEvents.UnionWith([0, 1]);
        (script.EventModes[0], script.EventModes[1]) = (DungeonModes.Normal, isSame ? DungeonModes.Normal : DungeonModes.Heroic);
        Assert.That(Verify().Checks[1].Result, Is.EqualTo(expected));
    }

    [TestCase(3, VerificationResult.Plausible)]
    [TestCase(0, VerificationResult.Differs)]
    public void ACastWithoutATargetCanBeOnItself(int withoutTarget, VerificationResult expected)
    {
        Fought(Bolt, [3000, 13000, 24000]);
        fights.Spells[Bolt].WithoutTarget = withoutTarget;
        CastsOf(0, Timed(3000, 4000, 10000, 11000) with { Target = CombatTarget.Self });
        Assert.That(Verify().Checks.Single().Result, Is.EqualTo(expected));
    }

    [TestCase(true, VerificationResult.Confirmed)]
    [TestCase(false, VerificationResult.Differs)]
    public void ANewEnemyIsANewAggro(bool sees, VerificationResult expected)
    {
        Fought(Bolt, [500, 9000]);
        if (sees)
            fights.Fights[0].Reactions.Add(8800);
        CastsOf(0, new CombatSpell { Spell = Bolt, Cast = CombatCast.Aggro, Target = CombatTarget.Victim });
        Assert.That(Verify().Checks.Single().Result, Is.EqualTo(expected));
    }

    [TestCase(HitSpell, 5, VerificationResult.Confirmed)]
    [TestCase(OtherHit, 5, VerificationResult.Differs)]
    [TestCase(OtherHit, 3, VerificationResult.CantTell)]
    public void ALineComesWithTheHitOfItsSpell(uint scripted, int times, VerificationResult result)
    {
        fights.LinesOfHits = LinesOfHits(times);
        script.Lines.Add(new ScriptedLine(new ScriptPlace(ScriptPart.Event, 0), 100, null, ["No whip!"]) { Hit = scripted });
        var verification = Verify();
        Assert.That(verification.Checks.Single().Result, Is.EqualTo(result));
        Assert.That(verification.Missing, Is.Empty);
    }

    [TestCase(500, Entry, VerificationResult.Confirmed)]
    [TestCase(9000, Entry, VerificationResult.Differs, Description = "it is gone much earlier")]
    [TestCase(500, null, VerificationResult.Differs, Description = "the credit is not in the event")]
    public void TheEndAfterAHitIsCompared(int afterMs, uint? credit, VerificationResult expected)
    {
        var place = new ScriptPlace(ScriptPart.Event, 0);
        script.AwaitedHits[place.Index] = Bolt;
        script.EndsOfHits.Add(new ScriptedHitEnd(place, Bolt, afterMs));
        script.Others.Add(new ScriptedOther(place, "Despawn"));
        if (credit is { } entry)
        {
            script.Credits.Add(new ScriptedCredit(place, entry));
            script.Others.Add(new ScriptedOther(place, "CallKilledMonster"));
        }

        var verification = CreatureVerifier.Verify(script, fights, EndedByHits(), spells, emotes);

        Assert.That(verification.Checks.Select(c => c.Result), Is.EqualTo(new[] { expected }), verification.Checks[0].Why);
        Assert.That(verification.Missing, Is.Empty);
    }

    [TestCase(true, 0, Description = "what the event does was chosen by its author")]
    [TestCase(false, 1)]
    public void AnEndAfterAHitIsMissingWhenNoEventWaitsForIt(bool isAwaited, int missing)
    {
        if (isAwaited)
            script.AwaitedHits[0] = Bolt;
        Assert.That(CreatureVerifier.Verify(script, fights, EndedByHits(), spells, emotes).Missing, Has.Count.EqualTo(missing));
    }

    private static AmbientRecord EndedByHits() => new() { Entry = Entry, EndsOfHits = [new HitEnd(Bolt, 12, 12, new TimeRange(100, 400), Entry, [5])] };

    [Test]
    public void TheLinesAfterHitsAreMissing()
    {
        fights.LinesOfHits = LinesOfHits(3);
        Assert.That(Verify().Missing.Single().What, Does.Contain("No whip!"));
    }

    [Test]
    public void OnlyTheNewTextOfARandomLineIsMissing()
    {
        fights.LinesOfHits = LinesOfHits(3, "Ouch!");
        script.StartedBy(new ScriptPlace(ScriptPart.Event, 0)).Lines.Add("Ouch!");
        Assert.That(Verify().Missing.Single().Text, Is.EqualTo("No whip!"));
    }

    private const uint HitSpell = 78317, OtherHit = 100;

    private static HitLines LinesOfHits(int times, params string[] others) =>
        new(HitSpell, [HitSpell], times, times, SceneStep.Saying(Entry, others.Prepend("No whip!").Select(text => new SniffEvent { Type = SniffEventType.Chat, Text = text })), [1]);

    [Test]
    public void ALineOfAnotherScriptIsNotMissing()
    {
        fights.Lines = [new CombatLine(CombatCast.Death, 100, 0, new SceneStep { Kind = SceneStepKind.Talk, Entry = Entry, Time = 0, Text = "Argh!" })];
        Assert.That(Verify().Missing, Has.Count.EqualTo(1));
        script.LinesOfOthers["Argh!"] = new SniffScriptUse(null, 5);
        var result = Verify();
        Assert.That(result.Missing, Is.Empty);
        Assert.That(result.Notes, Has.Some.Contains("Argh!"));
    }

    [TestCase(1, 9, 50, true, Description = "4 of 13 were killed at once, nothing tells what they said")]
    [TestCase(1, 0, 50, false)]
    public void LinesOfTheKilledOnesLeaveTheChanceOpen(int times, int unclear, int chance, bool fits) =>
        Assert.That(new CombatLine(CombatCast.Aggro, 5, 0, new SceneStep { Kind = SceneStepKind.Talk, Entry = Entry, Time = 0 }) { Occasions = 15, Times = times, UnclearTimes = unclear }.CanHaveChance(chance, 20), Is.EqualTo(fits));

    [TestCase(100, true)]
    [TestCase(10, false)]
    public void AChanceFromTwoCasesIsConfirmedWithADoubt(int chance, bool isSure)
    {
        fights.Lines = [new CombatLine(CombatCast.Aggro, 100, 0, new SceneStep { Kind = SceneStepKind.Talk, Entry = Entry, Time = 0, Text = "Die!" }) { Occasions = 2, Times = 2 }];
        script.Lines.Add(new ScriptedLine(new ScriptPlace(ScriptPart.Event, 0), chance, CombatCast.Aggro, ["Die!"]));
        var check = Verify().Checks.Single();
        Assert.That((check.Result, check.Why == null), Is.EqualTo((VerificationResult.Confirmed, isSure)));
    }

    /// <summary>The script has a timer for the hits of a longer spell.</summary>
    [TestCase(5, true)]
    [TestCase(1, false)]
    public void ThePausesOfEffectsAreNotTheOnesOfTheirSpell(int seconds, bool isRepeatWrong)
    {
        Fought(Shield, [3000]);
        fights.TriggeredCasts.Add(Bolt, 5);
        fights.Causes[Bolt] = Shield;
        spells.GetSpellEffectsCount(Shield).Returns(1);
        spells.GetSpellEffectTriggerSpell(Shield, 0).Returns(Bolt);
        spells.GetSpellDuration(Shield).Returns(TimeSpan.FromSeconds(seconds));
        Casts(Timed(2000, 3000, 4000, 6000));
        var check = Verify().Checks.Single();
        Assert.That((check.RightSpell, check.Faults.HasFlag(ScriptFaults.Repeat)), Is.EqualTo(((uint?)Shield, isRepeatWrong)));
    }

    /// <summary>5 s instead of 7 s alone is petty.</summary>
    [TestCase(12000, ScriptFaults.None)]
    [TestCase(1500, ScriptFaults.Repeat | ScriptFaults.FirstTime)]
    public void AFirstCastABitTooEarlyIsCorrectedWithTheRest(int pause, ScriptFaults faults)
    {
        Fought(Bolt, [5000, 5000 + pause, 5000 + 2 * pause]);
        Casts(Timed(7000, 10000, 12000, 17000));
        Assert.That(Verify().Checks.Single().Faults, Is.EqualTo(faults));
    }

    /// <summary>The repeat time is wrong for sure, so a first cast which was always later is corrected, too.</summary>
    [TestCase(10000, ScriptFaults.Repeat | ScriptFaults.FirstTime)]
    [TestCase(3000, ScriptFaults.Repeat)]
    public void AFirstCastWhichIsAlwaysLaterIsCorrectedWithTheRest(int first, ScriptFaults faults)
    {
        int[] fight = [first, first + 15000, first + 30000, first + 45000];
        Fought(Bolt, fight, fight);
        Casts(Timed(2000, 6000, 4000, 7000));
        Assert.That(Verify().Checks.Single().Faults, Is.EqualTo(faults));
    }

    /// <summary>Its enemy came to it.</summary>
    [TestCase(2, false)]
    [TestCase(3, true)]
    public void AFewFightsWithOneShotAreNoLongerPause(int count, bool isWrong)
    {
        for (int i = 0; i < count; ++i)
            Fought(Bolt, [0]);
        fights.Spells[Bolt].FightsWith = count;
        fights.Spells[Bolt].LongestWithout = fights.Spells[Bolt].LongestWhileCasting = 21600;
        Casts(new CombatSpell { Spell = Bolt, Cast = CombatCast.Range, RangeMax = 40, Target = CombatTarget.Victim, IsMainSpell = true, RepeatMin = 3400, RepeatMax = 4800 });
        Assert.That(Verify().Checks.Single().Result == VerificationResult.Differs, Is.EqualTo(isWrong));
    }

    [TestCase(true, VerificationResult.Differs)]
    [TestCase(false, VerificationResult.CantTell, Description = "with the spells of the core nothing would be left of it")]
    public void AnEffectIsReplacedByItsCauseWhenTheCoreHasItToo(bool castsInCore, VerificationResult expected)
    {
        Fought(Shield, [5000, 10000, 15000]);
        fights.TriggeredCasts.Add(Bolt, 5);
        fights.Causes[Bolt] = Shield;
        spells.GetSpellEffectsCount(Shield).Returns(1);
        spells.GetSpellEffectTriggerSpell(Shield, 0).Returns(castsInCore ? Bolt : 0u);
        Casts(Timed(4000, 6000, 5000, 5000));
        Assert.That(Verify().Checks.First().Result, Is.EqualTo(expected));
    }

    [TestCase(false, VerificationResult.Confirmed)]
    [TestCase(true, VerificationResult.Differs, Description = "the script of the core casts it a second time")]
    public async Task AnEffectOfAScriptBelongsToTheCreatureWhenTheCoreHasNone(bool hasScript, VerificationResult expected)
    {
        Fought(Shield, [5000, 10000, 15000]);
        fights.TriggeredCasts.Add(Bolt, 5);
        fights.Causes[Bolt] = Shield;
        spells.Exists(Bolt).Returns(true);
        spells.GetSpellEffectsCount(Shield).Returns(1);
        spells.GetSpellEffectType(Shield, 0).Returns(SpellEffectType.Dummy);
        fights.LostEffects = await EffectsOfScripts.Find(fights, _ => Task.FromResult(hasScript), spells);
        Casts(Timed(4000, 6000, 5000, 5000));
        Casts(Timed(4000, 6000, 5000, 5000) with { Spell = Shield });
        Assert.That(Verify().Checks.First().Result, Is.EqualTo(expected));
    }

    [Test]
    public void EffectsOfScriptsFollowEachOther()
    {
        var lost = new Dictionary<uint, uint> { [2] = 1, [3] = 2, [1] = 3, [9] = 8 };
        Assert.That(EffectsOfScripts.After(1, lost), Is.EqualTo(new uint[] { 2, 3 }));
        Assert.That(EffectsOfScripts.After(5, lost), Is.Empty);
    }

    [Test]
    public void AnEffectOfAnAuraOutsideOfFightsIsNotUnseen()
    {
        fights.TriggeredCasts.Add(Bolt, 5);
        script.Ambient.Add(new ScriptedAmbient(new ScriptPlace(ScriptPart.Event, 0), new AmbientAction { Kind = AmbientKind.Spell, Spell = Bolt, RepeatMin = 5000, RepeatMax = 6000 }, true));
        Assert.That(Verify().Checks.Single().Why, Does.Contain("as the effect of"));
    }

    [TestCase(1, VerificationResult.CantTell)]
    [TestCase(3, VerificationResult.Differs)]
    public void ALineAtAnotherMomentHasToBeSaidOften(int times, VerificationResult expected)
    {
        fights.Said["For the Alliance!"] = times;
        script.Lines.Add(new ScriptedLine(new ScriptPlace(ScriptPart.Event, 0), 100, CombatCast.Aggro, ["For the Alliance!"]));
        Assert.That(Verify().Checks.Single().Result, Is.EqualTo(expected));
    }

    [TestCase(0, VerificationResult.NotSeen)]
    [TestCase(1, VerificationResult.CantTell)]
    public void ALineInAnotherLanguageIsNotMissing(int unclearLines, VerificationResult expected)
    {
        for (int i = 0; i < 5; ++i)
            fights.Fights.Add(new Fight { Guid = "c", FirstPacket = 1, StartMs = 0, SeenFromMs = 0, EndMs = FightLength });
        fights.UnclearLines = unclearLines;
        script.Lines.Add(new ScriptedLine(new ScriptPlace(ScriptPart.Event, 0), 100, CombatCast.Aggro, ["For the Alliance!"]));
        Assert.That(Verify().Checks.Single().Result, Is.EqualTo(expected));
    }

    [TestCase(3, true, VerificationResult.Differs)]
    [TestCase(3, false, VerificationResult.Confirmed)]
    [TestCase(2, true, VerificationResult.Confirmed, Description = "too few to tell")]
    public void ATimerWhichRunsInFightsHasToComeInThem(int fightCount, bool alsoInFights, VerificationResult expected)
    {
        for (int i = 0; i < fightCount; ++i)
            fights.Fights.Add(new Fight { Guid = "c", FirstPacket = 1, StartMs = 0, SeenFromMs = 0, EndMs = FightLength });
        var seen = new AmbientObservation { Count = 4 };
        seen.Intervals.AddRange([5000, 6000, 5500]);
        var record = new AmbientRecord { Entry = Entry, Actions = { [AmbientKey.Of(Bolt)] = seen } };
        script.Ambient.Add(new ScriptedAmbient(new ScriptPlace(ScriptPart.Event, 0), new AmbientAction { Kind = AmbientKind.Spell, Spell = Bolt, RepeatMin = 5000, RepeatMax = 6000 }, true) { AlsoInFights = alsoInFights });
        Assert.That(CreatureVerifier.Verify(script, fights, record, spells, emotes).Checks.Single().Result, Is.EqualTo(expected));
    }

    private void CastsOf(int index, CombatSpell how) => script.Casts.Add(new ScriptedCast(new ScriptPlace(ScriptPart.Event, index), 100, how.Spell, how));

    [Test]
    public void TheSameEventTwiceDiffers()
    {
        Fought(Bolt, [3000, 13000, 24000]);
        CastsOf(0, Timed(3000, 4000, 10000, 11000));
        CastsOf(1, Timed(3000, 4000, 10000, 11000));
        Assert.That(Verify().Checks.Select(c => c.Result), Is.EqualTo(new[] { VerificationResult.Confirmed, VerificationResult.Differs }));

        var casts = fights.Fights[0].Casts;
        for (int i = 0; i < casts.Count; ++i)
            casts[i] = casts[i] with { IsTwice = true };
        fights.Spells[Bolt].Twice = casts.Count;
        Assert.That(Verify().Checks.Select(c => c.Result), Is.All.EqualTo(VerificationResult.Confirmed), "the sniff has both casts");
    }

    [Test]
    public void CastFlagsWhichTheSniffContradictsDiffer()
    {
        Fought(Bolt, [3000, 13000, 24000]);
        Casts(Timed(3000, 4000, 10000, 11000) with { Target = CombatTarget.RandomEnemy, NeedsNoAura = true, OnlyPlayers = true });
        Assert.That(Verify().Checks.Single().Result, Is.EqualTo(VerificationResult.Plausible), Verify().Checks.Single().Why);
        var seen = fights.Spells[Bolt];
        (seen.OverOwnAura, seen.OnCreatures) = (2, 1);
        var check = Verify().Checks.Single();
        Assert.That((check.Result, check.Faults), Is.EqualTo((VerificationResult.Differs, ScriptFaults.CastFlags)));
        Assert.That(check.Why, Does.Contain("aura").And.Contain("players only"));
    }

    [TestCase(10000, VerificationResult.Differs)]
    [TestCase(FightLength, VerificationResult.CantTell)]
    public void ATimerCantEndTheFightInTheMiddle(int after, VerificationResult result)
    {
        Fought(Bolt, [3000]);
        script.Others.Add(new ScriptedOther(new ScriptPlace(ScriptPart.Event, 0), "Evade", after));
        Assert.That(Verify().Checks.Select(c => c.Result), result == VerificationResult.Differs ? Has.Some.EqualTo(result) : Has.None.EqualTo(VerificationResult.Differs));
    }

    [Test]
    public void AnEventInANeverSetPhaseDiffersOnce()
    {
        Fought(Bolt, [3000, 13000, 24000]);
        CastsOf(0, Timed(3000, 4000, 10000, 11000));
        script.EventsWhichNeverRun[0] = DeadEventReason.Phase;
        Assert.That(Verify().Checks.Single().Why, Does.Contain("never runs"));
    }

    [Test]
    public void ADeathAtTheBeginningDiffers()
    {
        Fought(Bolt, [3000]);
        script.Others.Add(new ScriptedOther(new ScriptPlace(ScriptPart.Event, 0), "Die", 0));
        script.Others.Add(new ScriptedOther(new ScriptPlace(ScriptPart.Event, 1), "20"));
        Assert.That(Verify().Checks.Select(c => c.Result), Is.EqualTo(new[] { VerificationResult.Differs, VerificationResult.CantTell }));
    }

    [Test]
    public void ARangeWhereTheSpellDoesNotReachDiffers()
    {
        spells.GetSpellRange(Bolt).Returns(new SpellRange(8, 30));
        CombatSpell From(int min, int max) => new() { Spell = Bolt, Cast = CombatCast.Range, RangeMin = min, RangeMax = max };
        CastsOf(0, From(0, 5));
        CastsOf(1, From(30, 60));
        CastsOf(2, From(0, 40));
        Assert.That(Verify().Checks.Select(c => c.Why?.Contains("always fail")), Is.EqualTo(new[] { true, true, false }));
    }

    [TestCase(true)]
    [TestCase(false)]
    public void AnotherSpellWithTheNameIsTold(bool hasSpellData)
    {
        // (without data every spell "exists" and has the same name)
        spells.Exists(Arg.Any<uint>()).Returns(true);
        spells.SpellCount.Returns(hasSpellData ? 2 : 0);
        spells.GetName(Bolt).Returns("Bolt");
        spells.GetName(Shield).Returns("Bolt");
        Fought(Shield, [3000]);
        CastsOf(0, Timed(3000, 4000, 10000, 11000));
        var check = Verify().Checks.Single();
        Assert.That((check.Result, check.RightSpell), Is.EqualTo(hasSpellData ? (VerificationResult.Differs, (uint?)Shield) : (VerificationResult.CantTell, null)));
    }

    /// <summary>The Frostbolt of Artruis has another number and a third of the damage in the clients of today.</summary>
    [TestCase(true, VerificationResult.CantTell)]
    [TestCase(false, VerificationResult.Differs)]
    public void ASpellOfTheTimeOfTheCoreStays(bool hasNewerClient, VerificationResult result)
    {
        spells.Exists(Arg.Any<uint>()).Returns(true);
        spells.SpellCount.Returns(2);
        spells.GetName(Arg.Any<uint>()).Returns("Bolt");
        Fought(Shield, [3000]);
        CastsOf(0, Timed(3000, 4000, 10000, 11000));
        var report = CreatureVerifier.Verify(script, fights, null, spells, emotes, hasNewerClient);
        Assert.That(report.Checks.Select(c => (c.Result, c.RightSpell)), Is.EqualTo(new[] { (result, (uint?)Shield) }));
        Assert.That(report.Missing, hasNewerClient ? Is.Empty : Is.Not.Empty);
    }

    /// <summary>6600 is the speed of a racer, 6660 a shot.</summary>
    [TestCase(6660u, true)]
    [TestCase(6606u, true)]
    [TestCase(6661u, false)]
    [TestCase(66600u, false)]
    public void AMistypedSpellIsReplaced(uint cast, bool isTypo)
    {
        const uint typed = 6600;
        spells.Exists(Arg.Any<uint>()).Returns(true);
        spells.SpellCount.Returns(2);
        spells.GetName(typed).Returns("Racer Speed");
        spells.GetName(cast).Returns("Shoot");
        Fought(cast, [3000], [3000], [3000], [3000]);
        CastsOf(0, Timed(3000, 4000, 10000, 11000) with { Spell = typed });
        var check = Verify().Checks.Single();
        Assert.That((check.Result, check.RightSpell), Is.EqualTo(isTypo ? (VerificationResult.Differs, (uint?)cast) : (VerificationResult.NotSeen, null)), check.Why);
    }

    [TestCase(12345u, 12354u, true)]
    [TestCase(12345u, 15342u, false)]
    [TestCase(12345u, 12345u, false)]
    [TestCase(133u, 143u, false)]
    public void MistypedNumbers(uint typed, uint right, bool isLike) => Assert.That(MistypedSpell.IsLike(typed, right), Is.EqualTo(isLike));

    /// <summary>In heroic dungeons newer clients show the spell of the normal ones.</summary>
    [Test]
    public void TheSpellOfTheOtherDifficultyIsNoCorrection()
    {
        spells.Exists(Arg.Any<uint>()).Returns(true);
        spells.SpellCount.Returns(2);
        spells.GetName(Arg.Any<uint>()).Returns("Bolt");
        Fought(Shield, [3000]);
        var fight = new Fight { Guid = "c", FirstPacket = 1, StartMs = 0, SeenFromMs = 0, EndMs = FightLength, Mode = DungeonModes.Heroic };
        fight.Casts.AddRange(fights.Fights[0].Casts);
        fights.Fights[0] = fight;
        CastsOf(0, Timed(3000, 4000, 10000, 11000));
        script.Casts.Add(script.Casts[0] with { Place = new ScriptPlace(ScriptPart.Event, 1), Spell = Shield });
        (script.EventModes[0], script.EventModes[1]) = (DungeonModes.Heroic, DungeonModes.Normal);
        var check = Verify();
        Assert.That(check.Checks.Where(c => c.Place.Index == 0).Select(c => c.Result), Is.EqualTo(new[] { VerificationResult.CantTell }));
        Assert.That(check.Missing, Is.Empty);
    }

    [TestCase(SpellEffectType.Dummy, false)]
    [TestCase(SpellEffectType.SchoolDamage, true)]
    public void ASpellWhichNeedsAScriptOfTheServerIsNoCorrection(SpellEffectType effect, bool isWrong)
    {
        spells.Exists(Arg.Any<uint>()).Returns(true);
        spells.SpellCount.Returns(2);
        spells.GetName(Arg.Any<uint>()).Returns("Bolt");
        spells.GetSpellEffectsCount(Arg.Any<uint>()).Returns(1);
        spells.GetSpellEffectType(Bolt, 0).Returns(SpellEffectType.Charge);
        spells.GetSpellEffectType(Shield, 0).Returns(effect);
        Fought(Shield, [3000]);
        CastsOf(0, Timed(3000, 4000, 10000, 11000));
        Assert.That(Verify().Checks.Single().Result == VerificationResult.Differs, Is.EqualTo(isWrong));
    }

    /// <summary>An effect casts it, so it was cast.</summary>
    [Test]
    public void ATriggeredCastIsNotReplacedByOneWithItsName()
    {
        spells.Exists(Arg.Any<uint>()).Returns(true);
        spells.SpellCount.Returns(2);
        spells.GetName(Arg.Any<uint>()).Returns("Bolt");
        Fought(Shield, [3000]);
        fights.TriggeredCasts.Add(Bolt, 1);
        CastsOf(0, Timed(3000, 4000, 10000, 11000));
        var check = Verify();
        Assert.That(check.Checks.Single().Result, Is.EqualTo(VerificationResult.CantTell));
        Assert.That(check.Missing, Is.Empty);
    }

    /// <summary>The corrected event needs the target, too.</summary>
    [TestCase(3, false)]
    [TestCase(0, true)]
    public void TheTargetOfAnotherSpellWithTheNameIsCompared(int onOthers, bool isWrong)
    {
        spells.Exists(Arg.Any<uint>()).Returns(true);
        spells.SpellCount.Returns(2);
        spells.GetName(Arg.Any<uint>()).Returns("Bolt");
        fights.Spells = new Dictionary<uint, CombatObservation> { [Shield] = new() { Spell = Shield, OnOthers = onOthers, OnSelf = 3 - onOthers, First = [3000] } };
        fights.AllCasts.Add(Shield, 1);
        CastsOf(0, Timed(3000, 4000, 10000, 11000));
        var check = Verify().Checks.Single();
        Assert.That((check.RightSpell, check.Faults.HasFlag(ScriptFaults.Target)), Is.EqualTo(((uint?)Shield, isWrong)));
    }

    [Test]
    public void AHealOnTheEnemyDiffers()
    {
        fights.Spells = new Dictionary<uint, CombatObservation> { [Bolt] = new() { Spell = Bolt, IsHeal = true, OnOthers = 3, First = [3000] } };
        CastsOf(0, Timed(3000, 4000, 10000, 11000));
        Assert.That(Verify().Checks.Single().Why, Does.Contain("for friends"));
    }

    [TestCase(false, 1)]
    [TestCase(true, 0, Description = "an action of the script kills it, too")]
    public void ASuicideWhichTheScriptLacksIsMissing(bool dies, int missing)
    {
        spells.Exists(Bolt).Returns(true);
        spells.GetSpellEffectsCount(Bolt).Returns(1);
        spells.GetSpellEffectType(Bolt, 0).Returns(SpellEffectType.InstaKill);
        spells.GetSpellEffectTargetType(Bolt, 0).Returns((SpellTarget.UnitCaster, SpellTarget.NoTarget));
        SniffEvent Event(SniffEventType type, uint? spell) => new() { Type = type, Guid = "a", Entry = Entry, ObjectType = UniversalHighGuid.Creature, Spell = spell };
        fights.DeathSpells = DeathSpells.Find([[Event(SniffEventType.SpellCast, Bolt), Event(SniffEventType.Death, null)]], spell => spell == Bolt, _ => true);
        script.Dies = dies;
        var verification = Verify();
        Assert.That(verification.Missing, Has.Count.EqualTo(missing));
        Assert.That(verification.Notes, Has.Count.EqualTo(1 - missing));
    }

    [TestCase(50, VerificationResult.Plausible, Description = "one hit killed it")]
    [TestCase(8000, VerificationResult.Differs)]
    public void ACastAtTheDeathCanBeOfTheAggro(int fightMs, VerificationResult expected)
    {
        SniffEvent Event(SniffEventType type, string guid, uint? spell) => new() { Type = type, Guid = guid, Entry = Entry, ObjectType = UniversalHighGuid.Creature, Spell = spell };
        fights.DeathSpells = DeathSpells.Find([.. new[] { "a", "b", "c" }.Select(guid => new[] { Event(SniffEventType.SpellCast, guid, Bolt), Event(SniffEventType.Death, guid, null) })], _ => false, _ => true);
        fights.Fights.Add(new Fight { Guid = "a", FirstPacket = 1, StartMs = 0, SeenFromMs = 0, EndMs = fightMs });
        fights.Deaths = 3;
        Casts(new CombatSpell { Spell = Bolt, Cast = CombatCast.Aggro, Target = CombatTarget.Self });
        Assert.That(Verify().Checks.Single().Result, Is.EqualTo(expected));
    }

    /// <summary>The necrolyte 27356 casts it on its way, its script only at low health.</summary>
    [TestCase(CombatCast.LowHealth, 1)]
    [TestCase(CombatCast.Timed, 1)]
    [TestCase(CombatCast.Aggro, 0, Description = "the start of the fight is told after it")]
    public void ASpellOfTheFightsWhichComesOnlyOutsideOfThemIsTold(CombatCast cast, int notes)
    {
        fights.AllCasts.Add(Bolt, 1);
        Casts(new CombatSpell { Spell = Bolt, Cast = cast, Target = CombatTarget.Victim });
        Assert.That(Verify().Notes.Count(n => n.Contains("only seen outside of them")), Is.EqualTo(notes));
    }

    [Test]
    public void StartedScriptsAreConfirmedByAPart([Values] bool isOnlyAura)
    {
        if (isOnlyAura)
            fights.Auras.Add(Bolt);
        else
            fights.AllCasts.Add(Bolt, 1);
        var started = script.StartedBy(new ScriptPlace(ScriptPart.Event, 0));
        started.Casts.UnionWith([Bolt, Shield]);
        var check = Verify().Checks.Single();
        Assert.That(check.Result, Is.EqualTo(VerificationResult.Confirmed));
        Assert.That(check.Why, Does.Contain("Not seen"));
    }

    [Test]
    public void CastsBeforeTheTimerDiffer()
    {
        Fought(Bolt, [3000, 8000, 13000, 18000, 23000, 28000]);
        Casts(Timed(3000, 4000, 10000, 11000));
        var check = Verify().Checks.Single();
        Assert.That(check.Result, Is.EqualTo(VerificationResult.Differs));
        Assert.That(check.Why, Does.Contain("The next casts"));
        Assert.That(check.Seen!.Repeat, Is.EqualTo(new SeenRange(5000, 5000, 5000)));
    }

    [Test]
    public void ACreatureWhichWasBusyCastsLater()
    {
        Fought(Bolt, [3000, 13000], [6500, 17500]);
        Casts(Timed(3000, 4000, 10000, 11000));
        Assert.That(Verify().Checks.Single().Result, Is.EqualTo(VerificationResult.Plausible), Verify().Checks.Single().Why);
    }

    [TestCase(7u, false, Bolt)]
    [TestCase(7u, true, null)]
    [TestCase(8u, false, null)]
    public void ACreditWhichASpellGivesIsNoAction(uint creature, bool isCast, uint? right)
    {
        spells.GetSpellEffectsCount(Shield).Returns(1);
        spells.GetSpellEffectType(Shield, 0).Returns(SpellEffectType.KillCredit);
        spells.GetSpellEffectMiscValueA(Shield, 0).Returns(7u);
        spells.GetSpellEffectsCount(Bolt).Returns(1);
        spells.GetSpellEffectTriggerSpell(Bolt, 0).Returns(Shield);
        fights.AllCasts.Add(Bolt, 5, 6);
        script.Credits.Add(new ScriptedCredit(new ScriptPlace(ScriptPart.Event, 1), creature));
        if (isCast)
            script.Casts.Add(new ScriptedCast(new ScriptPlace(ScriptPart.Event, 0), 100, Bolt, null));
        var check = Verify().Checks.SingleOrDefault(c => c.Place.Index == 1);
        Assert.That(check?.Result, Is.EqualTo(creature == 7 ? VerificationResult.Differs : null));
        Assert.That(check?.RightSpell, Is.EqualTo(right));
    }

    [TestCase(1, true)]
    [TestCase(2, true)]
    [TestCase(3, false)]
    public void FewPausesAreOnlyPlausible(int pauses, bool isPlausible)
    {
        Fought(Bolt, [.. Enumerable.Range(0, pauses + 1).Select(i => 3000 + i * 10000)]);
        Casts(Timed(3000, 4000, 9500, 11000));
        var result = Verify();
        Assert.That(result.Score, Is.EqualTo(100));
        Assert.That(result.Plausible, Is.EqualTo(isPlausible ? 1 : 0));
    }

    [Test]
    public void ASpellNeverCastInLongFights()
    {
        Fought(Bolt, [], [], []);
        Casts(Timed(3000, 4000, 10000, 11000));
        Assert.That(Verify().Checks.Single().Result, Is.EqualTo(VerificationResult.NotSeen));
    }

    [Test]
    public void FightsSeenFromTheMiddleCountToo()
    {
        for (int i = 0; i < 2; ++i)
            fights.Fights.Add(new Fight { Guid = "c", FirstPacket = 1, StartMs = null, SeenFromMs = 5000, EndMs = 85000 });
        Casts(Timed(3000, 4000, 10000, 11000));
        var check = Verify().Checks.Single();
        Assert.That(check.Result, Is.EqualTo(VerificationResult.NotSeen));
        Assert.That(check.Why, Does.Contain("4 times in 2 fights"));
        // nothing tells if the only cast was before
        script.Casts.Clear();
        Casts(Timed(3000, 4000, 0, 0));
        Assert.That(Verify().Checks.Single().Result, Is.EqualTo(VerificationResult.CantTell));
    }

    [Test]
    public void TooFewFightsTellNothing()
    {
        Fought(Bolt, []);
        Casts(Timed(3000, 4000, 10000, 11000));
        var result = Verify();
        Assert.That(result.Checks.Single().Result, Is.EqualTo(VerificationResult.CantTell));
        Assert.That(result.Score, Is.Null);
    }

    [Test]
    public void TheTargetIsCompared()
    {
        Fought(Bolt, [3000]);
        Casts(Timed(3000, 4000, 40000, 40000) with { Target = CombatTarget.Self });
        Assert.That(Verify().Checks.Single().Why, Does.Contain("on itself"));
    }

    [Test]
    public void WhatTheScriptLacks()
    {
        Fought(Bolt, [3000]);
        spells.Exists(Shield).Returns(true);
        var result = Verify();
        Assert.That(result.Missing.Single().Spell, Is.EqualTo(Bolt));
        Assert.That(result.Score, Is.Zero);
    }

    [Test]
    public void SeveralEventsOfOneSpellShareTheCasts()
    {
        Fought(Bolt, [500, 9000]);
        Casts(new CombatSpell { Spell = Bolt, Cast = CombatCast.Aggro, Target = CombatTarget.Victim });
        Casts(Timed(9000, 9000, 40000, 40000));
        Assert.That(Verify().Checks.Select(c => c.Result), Is.All.EqualTo(VerificationResult.Confirmed));
    }

    [Test]
    public void ACastOfAnotherMomentIsConfirmedWhenItWasSeen()
    {
        fights.AllCasts.Add(Shield, 714);
        script.Casts.Add(new ScriptedCast(new ScriptPlace(ScriptPart.Event, 0), 100, Shield, null));
        var check = Verify().Checks.Single();
        Assert.That(check.Result, Is.EqualTo(VerificationResult.Confirmed));
        Assert.That(check.Packets, Is.EqualTo(new[] { 714 }));
    }

    [Test]
    public void WhatThePlayerCastsTellsNothing()
    {
        Fought(Bolt, [], [], [], []);
        fights.CastByPlayer.Add(Bolt);
        Casts(Timed(0, 0, 0, 0));
        Assert.That(Verify().Checks.Single().Result, Is.EqualTo(VerificationResult.CantTell));
    }

    [Test]
    public void ASpellOfAStartedScriptIsNotMissing()
    {
        Fought(Bolt, [3000]);
        script.Auras.Add(Bolt);
        Assert.That(Verify().Missing, Is.Empty);
    }

    [Test]
    public void ASpellOfAnyTimeIsNotMissedInFights()
    {
        Fought(Bolt, [], [], [], []);
        fights.SpellsOfAnyTime = [Bolt];
        fights.AllCasts.Add(Bolt, 5);
        Casts(Timed(1000, 2000, 3000, 4000));
        Assert.That(Verify().Checks.Single().Result, Is.EqualTo(VerificationResult.CantTell));
    }

    [TestCase(CombatCast.HurtFriend)]
    [TestCase(CombatCast.FriendWithoutBuff)]
    public void NobodyKnowsIfAFriendNeededItAgain(CombatCast cast)
    {
        Fought(Bolt, [1000]);
        Casts(new CombatSpell { Spell = Bolt, Cast = cast, Target = CombatTarget.Friend, HealthPct = 40, RepeatMin = 15000, RepeatMax = 20000 });
        fights.Spells[Bolt].LongestWithout = fights.Spells[Bolt].LongestWhileCasting = 66000;
        Assert.That(Verify().Checks.Single().Result, Is.Not.EqualTo(VerificationResult.Differs), Verify().Checks.Single().Why);
    }

    [Test]
    public void ARepeatWhichNeverCameDiffers()
    {
        Fought(Bolt, [1000]);
        Casts(Timed(0, 2000, 5000, 9000));
        fights.Spells[Bolt].LongestWithout = fights.Spells[Bolt].LongestWhileCasting = 32000;
        Assert.That(Verify().Checks.Single().Why, Does.Contain("No fight had a second cast"));
        fights.Spells[Bolt].LongestWithout = fights.Spells[Bolt].LongestWhileCasting = 8000;
        var check = Verify().Checks.Single();
        Assert.That(check.Result, Is.EqualTo(VerificationResult.Plausible), Verify().Checks.Single().Why);
        Assert.That(check.Why, Does.Contain("Only one cast was seen"));
    }

    [Test]
    public void FightsWithoutTheNextCastAreNotFightsWithoutTheCast()
    {
        Fought(Bolt, [1000, 7000], [1000, 7000], [1000, 7000], [1000, 7000], [], []);
        Casts(Timed(0, 2000, 6000, 6000));
        // two fights had none and four ended without the third cast: neither is more than what was seen
        Assert.That(Verify().Checks.Single().Result, Is.EqualTo(VerificationResult.Confirmed));
        fights.Spells[Bolt].Repeat.RemoveRange(1, 3);
        Assert.That(Verify().Checks.Single().Why, Does.Contain("1 times it came"));
    }

    [Test]
    public void AChanceMustFitHowOftenItWasCast()
    {
        Fought(Bolt, [3000], [3100], [3200], [3300], [3400], [3500]);
        Casts(Timed(3000, 4000, 40000, 40000), 10);
        Assert.That(Verify().Checks.Single().Why, Does.Contain("6 of 6 fights"));
        script.Casts.Clear();
        Casts(Timed(3000, 4000, 40000, 40000), 80);
        Assert.That(Verify().Checks.Single().Result, Is.EqualTo(VerificationResult.Plausible), Verify().Checks.Single().Why);
    }

    [Test]
    public void ATimerMuchShorterThanAllPausesDiffers()
    {
        Fought(Bolt, [3000, 28300]);
        Casts(Timed(3000, 4000, 3000, 5000));
        Assert.That(Verify().Checks.Single().Why, Does.Contain("came much later"));
    }

    [Test]
    public void AVeryWideTimerDiffers()
    {
        Fought(Bolt, [3000, 13000, 23000], [3000, 13100, 23000], [3000, 13000, 23200]);
        Casts(Timed(3000, 4000, 1000, 60000));
        Assert.That(Verify().Checks.Single().Result, Is.EqualTo(VerificationResult.Differs));
        script.Casts.Clear();
        Casts(Timed(3000, 4000, 9000, 12000));
        Assert.That(Verify().Checks.Single().Result, Is.EqualTo(VerificationResult.Confirmed));
    }

    [Test]
    public void ALineSaidAtOtherMomentsTooTellsNothing()
    {
        fights.Said["Die!"] = 2;
        fights.SaidAt = [new SaidLine(CombatCast.Spawn, "Die!")];
        script.Lines.Add(new ScriptedLine(new ScriptPlace(ScriptPart.Event, 0), 100, CombatCast.Spawn, ["Die!"]));
        Assert.That(Verify().Checks.Single().Result, Is.EqualTo(VerificationResult.CantTell));
    }

    [Test]
    public void TheFirstCastTellsTheLimitOfTheHealth()
    {
        Fought(Bolt, [3000]);
        fights.Spells[Bolt].Health.AddRange([46, 44, 30, 28, 27, 25, 20]);
        fights.Spells[Bolt].HealthOfFirst.Add(46);
        Casts(new CombatSpell { Spell = Bolt, Cast = CombatCast.LowHealth, Target = CombatTarget.Victim, HealthPct = 30 });
        Assert.That(Verify().Checks.Single().Faults, Is.EqualTo(ScriptFaults.Health));
    }

    [Test]
    public void ALowHealthEventIsNotConfirmedByTheCastsOfATimer()
    {
        Fought(Bolt, [1000, 11000]);
        fights.Spells[Bolt].Health.AddRange([95, 48]);
        Casts(Timed(0, 2000, 9000, 11000));
        Casts(new CombatSpell { Spell = Bolt, Cast = CombatCast.LowHealth, Target = CombatTarget.Victim, HealthPct = 15 });
        Assert.That(Verify().Checks.Select(c => c.Result), Is.EqualTo(new[] { VerificationResult.Confirmed, VerificationResult.CantTell }));
    }

    /// <summary>The event plays one of its emotes: which one is random, but the timer of the event is not.</summary>
    [TestCase(10900, VerificationResult.Differs)]
    [TestCase(24000, VerificationResult.Confirmed)]
    [TestCase(70000, VerificationResult.Confirmed, Description = "the other action can come several times before")]
    public void ARandomActionComesNotBeforeTheTimer(int pause, VerificationResult expected)
    {
        var seen = new AmbientObservation { Count = 6 };
        seen.Emotes[1] = 4;
        seen.Emotes[22] = 2;
        seen.Intervals.AddRange([pause, pause, pause, pause]);
        foreach (uint emote in (uint[])[1, 22])
            script.Ambient.Add(new ScriptedAmbient(new ScriptPlace(ScriptPart.Event, 0),
                new AmbientAction { Kind = AmbientKind.Emotes, Emotes = [emote], RepeatMin = 20000, RepeatMax = 30000 }, false));
        var checks = CreatureVerifier.Verify(script, fights, new AmbientRecord { Entry = Entry, Actions = { [AmbientKey.Emotes] = seen } }, spells, emotes).Checks;
        Assert.That(checks.Select(c => c.Result), Has.All.EqualTo(expected));
    }

    [Test]
    public void OnlyDraftedPartsContradictTheirSniff()
    {
        Fought(Bolt, [1000, 11000], [1000, 11000], [1000, 11000]);
        Casts(Timed(0, 2000, 9000, 11000));
        Casts(Timed(0, 2000, 60000, 70000));
        var result = Verify();
        var wrong = result.Checks.Single(c => c.Result == VerificationResult.Differs);
        Assert.That(result.Contradictions(null).Single(), Does.Contain(wrong.Why!));
        Assert.That(result.Contradictions(new HashSet<ScriptPlace> { wrong.Place }).Count(), Is.EqualTo(1));
        Assert.That(result.Contradictions(new HashSet<ScriptPlace>()), Is.Empty);
    }

    [TestCase("Bolt", 6, VerificationResult.Differs)]
    [TestCase("Bolt", 2, VerificationResult.CantTell, Description = "too few to tell")]
    [TestCase("Shield", 6, VerificationResult.CantTell)]
    public void ASpellOfTheSameNameOutsideOfFightsIsTold(string name, int count, VerificationResult expected)
    {
        spells.GetName(Bolt).Returns("Bolt");
        spells.GetName(Shield).Returns(name);
        var seen = new AmbientObservation { Count = count };
        seen.Intervals.AddRange([5000, 6000]);
        script.Ambient.Add(new ScriptedAmbient(new ScriptPlace(ScriptPart.Event, 0), new AmbientAction { Kind = AmbientKind.Spell, Spell = Bolt, RepeatMin = 8000, RepeatMax = 16000 }, false));
        var check = CreatureVerifier.Verify(script, fights, new AmbientRecord { Entry = Entry, Actions = { [AmbientKey.Of(Shield)] = seen } }, spells, emotes).Checks.Single();
        Assert.That(check.Result, Is.EqualTo(expected), check.Why);
    }
}
