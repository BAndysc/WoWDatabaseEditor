using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using WDE.Common.Services;
using WDE.PacketViewer.Extraction.Drafts;

namespace WDE.PacketViewer.Test.Extraction;

public class CombatPlannerTests
{
    private readonly List<string> notes = new();

    [SetUp]
    public void Setup() => notes.Clear();

    private CombatSpell Plan(CombatObservation seen, params CombatPrecedent[] precedents) => CombatPlanner.Plan(seen, precedents, notes, "x");

    private static CombatPrecedent Other(uint entry, CombatCast cast, CombatTarget target = CombatTarget.Victim, int healthPct = 0) => new(entry, new CombatSpell
    {
        Spell = 1, Cast = cast, Target = target, HealthPct = healthPct, FirstMin = 1000, FirstMax = 4000, RepeatMin = 10000, RepeatMax = 14000
    });

    [Test]
    public void WhatNeedsAnEnemyIsNotCastOnItself() =>
        Assert.That(Plan(new CombatObservation { Spell = 1, First = { 6000 }, OnSelf = 3, NeedsEnemy = true }).Target, Is.EqualTo(CombatTarget.Victim));

    [Test]
    public void ACastWhichComesLateDoesNotWaitForTheRange()
    {
        CombatCast After(params int[] first)
        {
            var seen = new CombatObservation { Spell = 1, OnOthers = first.Length };
            seen.First.AddRange(first);
            return Plan(seen, Other(5, CombatCast.Range), Other(6, CombatCast.Range), Other(7, CombatCast.Timed)).Cast;
        }

        Assert.That(After(3000, 9000), Is.EqualTo(CombatCast.Range));
        Assert.That(After(9000, 11000), Is.EqualTo(CombatCast.Timed));
    }

    [Test]
    public void ADoubtAboutTheDraftIsAQuestion()
    {
        var seen = new CombatObservation { Spell = 1, OnSelf = 7, LongestWithout = 90000, LatestMs = 30000 };
        seen.First.Add(3000);
        seen.Repeat.AddRange([3500, 3600, 3500, 3600, 3500, 3600]);
        Plan(seen);
        Assert.That(DraftQuestion.In(notes), Has.One.Contains("it stopped").And.One.Contains("stacks"));
    }

    [TestCase(false, 10000)]
    [TestCase(true, 120000, Description = "the others cast it while it is still there")]
    public void ABuffForAllAroundComesAgainWhenItIsOver(bool isBuffAround, int expected)
    {
        var seen = new CombatObservation { Spell = 1, OnOthers = 1, DurationMs = 120000, IsBuffAround = isBuffAround, IsAroundCaster = true };
        seen.First.Add(3000);
        Assert.That(Plan(seen, Other(5, CombatCast.Timed)).RepeatMin, Is.EqualTo(expected));
    }

    [TestCase(20000, 10000)]
    [TestCase(50000, 9000, Description = "with the pause of the others it had come long before")]
    public void WhatComesOnceAndLateIsNotCastAllTheTime(int first, int expected)
    {
        var seen = new CombatObservation { Spell = 1, OnOthers = 1 };
        seen.First.Add(first);
        Assert.That(Plan(seen, Other(5, CombatCast.Timed)).RepeatMin, Is.EqualTo(expected));
    }

    [TestCase(8, CombatCast.Range, 8, 25)]
    [TestCase(0, CombatCast.Timed, 0, 0)]
    public void AChargeWaitsUntilTheEnemyIsFartherAway(float nearest, CombatCast expected, int min, int max)
    {
        var seen = new CombatObservation { Spell = 1, OnOthers = 4, Range = new SpellRange(nearest, 25) };
        seen.First.AddRange([4000, 9000, 6000]);
        seen.Repeat.AddRange([9000]);
        var plan = Plan(seen);
        Assert.That((plan.Cast, plan.RangeMin, plan.RangeMax, plan.IsMainSpell), Is.EqualTo((expected, min, max, false)));
    }

    [TestCase(24, 16000, CombatCast.LowHealth)]
    [TestCase(45, 16000, CombatCast.Timed, Description = "the health is another one each time")]
    [TestCase(24, 10000, CombatCast.Timed, Description = "it always takes as long")]
    public void ASpellAtOneHealthIsNoTimer(float highest, int longest, CombatCast expected)
    {
        var seen = new CombatObservation { Spell = 1, OnOthers = 5, FightsWith = 5 };
        seen.Health.AddRange([19, 20, 22, 23, highest]);
        seen.First.AddRange([9500, 9800, 9900, 9900, longest]);
        Assert.That(Plan(seen).Cast, Is.EqualTo(expected));
    }

    [TestCase(22.4f, 47.9f, CombatCast.Timed, Description = "two of them began together and cast together with very different health")]
    [TestCase(40f, 49f, CombatCast.LowHealth)]
    public void ItselfAfterTheSameTimeIsATimer(float lowest, float highest, CombatCast expected)
    {
        var seen = new CombatObservation { Spell = 1, First = { 6109, 6265, 7016, 7531 }, Health = { lowest, lowest, highest, highest }, OnSelf = 4, FightsWith = 4 };
        Assert.That(Plan(seen).Cast, Is.EqualTo(expected));
    }

    [TestCase(6.2f, CombatCast.LowHealth)]
    [TestCase(90f, CombatCast.Timed)]
    public void WhoKillsItselfWaitsForItsHealth(float health, CombatCast expected)
    {
        var seen = new CombatObservation { Spell = 1, IsSuicide = true, Health = { health }, OnSelf = 1, FightsWith = 1 };
        Assert.That(Plan(seen).Cast, Is.EqualTo(expected));
    }

    [TestCase(2, CombatCast.LowHealth)]
    [TestCase(20, CombatCast.Timed)]
    [TestCase(0, CombatCast.Timed, Description = "it is shielded and goes on fighting")]
    public void OneCastNearTheDeathIsNoTimer(float health, CombatCast expected)
    {
        var seen = new CombatObservation { Spell = 1, First = { 9500 }, Health = { health }, OnOthers = 1, FightsWith = 1 };
        Assert.That(Plan(seen).Cast, Is.EqualTo(expected));
    }

    [TestCase(0, 0, 0, CombatCast.Aggro)]
    [TestCase(1500, 0, 0, CombatCast.Timed)]
    [TestCase(0, 5, 0, CombatCast.Timed, Description = "an attack comes again")]
    [TestCase(0, 0, 2, CombatCast.Timed, Description = "other fights began without it")]
    public void OneCastWithoutARangeWithTheFightIsNoTimer(int firstMs, int range, int without, CombatCast expected)
    {
        var seen = new CombatObservation { Spell = 1, First = { firstMs }, OnOthers = 1, FightsWith = 1, FightsWithout = without, Range = new SpellRange(0, range) };
        Assert.That(Plan(seen).Cast, Is.EqualTo(expected));
    }

    [TestCase(92000, 23.7f, CombatCast.LowHealth)]
    [TestCase(92000, 80f, CombatCast.Timed)]
    [TestCase(9000, 23.7f, CombatCast.Timed, Description = "a timer can end then")]
    public void WhatComesOnceAtTheEndOfALongFightIsOfItsHealth(int firstMs, float health, CombatCast expected)
    {
        var seen = new CombatObservation { Spell = 1, First = { firstMs }, Health = { health }, HealthOfFirst = { health }, OnSelf = 1, FightsWith = 1 };
        Assert.That(Plan(seen).Cast, Is.EqualTo(expected));
    }

    [Test]
    public void AnAuraOnItselfIsNotRepeatedTooSoon()
    {
        var plan = Plan(new CombatObservation { Spell = 1, First = { 2000 }, OnSelf = 1, IsAroundCaster = true, DurationMs = 90000 }, Other(5, CombatCast.Timed, CombatTarget.Self));
        Assert.That(plan.RepeatMin, Is.EqualTo(90000));
    }

    [TestCase(0, 4, 0, CombatTarget.RandomEnemyButVictim)]
    [TestCase(4, 3, 0, CombatTarget.RandomEnemy)]
    [TestCase(9, 1, 9, CombatTarget.Victim)]
    [TestCase(6, 0, 6, CombatTarget.Victim, TestName = "The sniff is against the random target of other scripts")]
    [TestCase(6, 0, 2, CombatTarget.RandomEnemy, TestName = "Nothing tells, so the other scripts do")]
    public void WhomItHitsWithItsWeaponTellsTheTarget(int onVictim, int onOther, int ofSeveral, CombatTarget target)
    {
        var seen = new CombatObservation { Spell = 1, First = { 2000 }, OnOthers = onVictim + onOther, OnVictim = onVictim, OnVictimOfSeveral = ofSeveral, OnOtherEnemy = onOther };
        Assert.That((onOther == 0 ? Plan(seen, Other(5, CombatCast.Timed, CombatTarget.RandomEnemy)) : Plan(seen)).Target, Is.EqualTo(target));
    }

    private static CombatPrecedent WithFlags(uint entry) => Other(entry, CombatCast.Timed, CombatTarget.RandomEnemy) is var other
        ? other with { Cast = other.Cast with { NeedsNoAura = true, OnlyPlayers = true } } : throw new System.InvalidOperationException();

    [TestCase(0, 0, true, true)]
    [TestCase(1, 0, false, true)]
    [TestCase(0, 1, true, false)]
    public void TheSniffIsAgainstTheFlagsOfOtherScripts(int overOwnAura, int onCreatures, bool needsNoAura, bool onlyPlayers)
    {
        var plan = Plan(new CombatObservation { Spell = 1, First = { 2000 }, OnOthers = 3, OverOwnAura = overOwnAura, OnCreatures = onCreatures }, WithFlags(5));
        Assert.That((plan.NeedsNoAura, plan.OnlyPlayers), Is.EqualTo((needsNoAura, onlyPlayers)));
    }

    [TestCase(1000, 20000, CombatCast.Aggro)]
    [TestCase(9000, 20000, CombatCast.Timed, Description = "it came later as well")]
    [TestCase(1000, 5000, CombatCast.Timed, Description = "no fight was long enough")]
    public void AnAttackOnlyAtTheBeginningIsNoTimer(int latest, int longestWithout, CombatCast cast)
    {
        var seen = new CombatObservation { Spell = 1, OnOthers = 9, First = { 0, 0, 100, 0, 800 }, Repeat = { 0, 1000, 900 }, LatestMs = latest, LongestWithout = longestWithout, LongestWhileCasting = longestWithout };
        Assert.That(Plan(seen).Cast, Is.EqualTo(cast));
    }

    [Test]
    public void ASpellOfTheOpeningIsCastOnce()
    {
        var seen = new CombatObservation { Spell = 1, OnSelf = 5, First = { 0, 0, 0 }, Repeat = { 1200, 2400 }, LatestMs = 3600, LongestWithout = 7250 };
        Assert.That(Plan(seen), Has.Property(nameof(CombatSpell.Cast)).EqualTo(CombatCast.Aggro).And.Property(nameof(CombatSpell.RepeatMax)).Zero);
        seen.LatestMs = 20000;
        Assert.That(Plan(seen).Cast, Is.EqualTo(CombatCast.Timed));
    }

    [TestCase(new[] { 0, 500, 900 }, 2500, true)]
    [TestCase(new[] { 6500, 7000, 18000 }, 4800, false, Description = "it fights in melee until then")]
    [TestCase(new[] { 0, 500, 900 }, 23500, false, Description = "it would only stand there")]
    public void ACasterKeepsItsDistanceOnlyForWhatItCastsAllTheTime(int[] first, int pause, bool isMain)
    {
        var other = Other(5, CombatCast.Range) with { Cast = new CombatSpell { Spell = 1, Cast = CombatCast.Range, IsMainSpell = true, RangeMax = 30, RepeatMin = pause, RepeatMax = pause * 2 } };
        var seen = new CombatObservation { Spell = 1, OnOthers = 3, IsShot = true, Range = new SpellRange(0, 30) };
        seen.First.AddRange(first);
        Assert.That(Plan(seen, other).IsMainSpell, Is.EqualTo(isMain));
    }

    [TestCase(new[] { 72f, 86, 79, 40, 30 }, 90)]
    [TestCase(new[] { 45f, 20, 48, 99 }, 50, Description = "one of them was hit in the meantime")]
    public void TheHealedOnesTellTheHealth(float[] health, int pct)
    {
        var seen = new CombatObservation { Spell = 1, First = { 2000 }, OnOthers = 5, IsHeal = true, IsForFriends = true };
        seen.HealthOfOthers.AddRange(health);
        Assert.That(Plan(seen).HealthPct, Is.EqualTo(pct));
    }

    [TestCase(0, 2)]
    [TestCase(1, 0)]
    public void ACastBarIsNotTriggered(int withBar, int flags)
    {
        var other = Other(5, CombatCast.Timed) with { Cast = new CombatSpell { Spell = 1, IsTriggered = true, CastFlags = 2 } };
        Assert.That(Plan(new CombatObservation { Spell = 1, First = { 2000 }, OnOthers = 3, WithBar = withBar }, other).CastFlags, Is.EqualTo(flags));
    }

    [TestCase(2, 25)]
    [TestCase(4, 100)]
    public void TheFightsSeenFromTheirBeginningTellTheChance(int whole, int chance)
    {
        var seen = new CombatObservation { Spell = 1, First = { 2000, 3000, 4000, 5000 }, OnOthers = 4, FightsWith = 4, FightsWithout = 12, WholeFightsWith = whole };
        seen.WithoutMs.AddRange(Enumerable.Repeat(60000, 12));
        Assert.That(Plan(seen, Other(5, CombatCast.Timed)).Chance, Is.EqualTo(chance));
    }

    [Test]
    public void ASpellOfFewLongFightsHasAChance()
    {
        CombatSpell After(int withoutMs) => Plan(new CombatObservation
        {
            Spell = 1, First = { 200, 300 }, OnOthers = 2, FightsWith = 2, FightsWithout = 6, WithoutMs = { withoutMs, withoutMs, withoutMs, withoutMs, withoutMs, withoutMs }
        }, Other(5, CombatCast.Timed));

        Assert.That(After(20000).Chance, Is.EqualTo(25));
        Assert.That(After(5000).Chance, Is.EqualTo(CombatSpell.Always));
        Assert.That(notes, Has.Some.Contains("The chance stands for that"));
    }

    [Test]
    public void ShotsAreForEnemiesWhichAreNotNextToIt()
    {
        CombatSpell Shoots(int fightsWithout) =>
            Plan(new CombatObservation { Spell = 1, First = { 500, 700 }, OnOthers = 2, IsShot = true, IsRangedAttack = true, FightsWith = 2, FightsWithout = fightsWithout }, Other(5, CombatCast.Timed));

        Assert.That((Shoots(6).Cast, Shoots(6).RangeMin, Shoots(6).IsMainSpell), Is.EqualTo((CombatCast.Range, 5, false)));
        Assert.That(Shoots(1).Cast, Is.EqualTo(CombatCast.Timed));
    }

    [Test]
    public void ItCastsOnlyFromWhereTheSpellReaches()
    {
        CombatSpell Shoots(float min, float max) =>
            Plan(new CombatObservation { Spell = 1, First = { 500 }, Repeat = { 2000, 2000 }, OnOthers = 3, IsShot = true, Range = new SpellRange(min, max) });

        Assert.That((Shoots(0, 30).RangeMin, Shoots(0, 30).RangeMax), Is.EqualTo((0, 30)));
        Assert.That((Shoots(8, 100).RangeMin, Shoots(8, 100).RangeMax), Is.EqualTo((8, 40)));
        Assert.That((Shoots(50, 80).RangeMin, Shoots(50, 80).RangeMax), Is.EqualTo((50, 80)));
    }

    [Test]
    public void TheSniffKnowsTheTargetBetterThanOtherScripts()
    {
        Assert.That(Plan(new CombatObservation { Spell = 1, First = { 4000 }, OnOthers = 8 }, Other(5, CombatCast.Timed, CombatTarget.Self)).Target, Is.EqualTo(CombatTarget.Victim));
    }

    [TestCase(47000, CombatCast.LowHealth)]
    [TestCase(9000, CombatCast.Timed, Description = "too short to tell")]
    public void ALongFightWithoutItHadTooMuchHealth(int without, CombatCast expected) =>
        Assert.That(Plan(new CombatObservation { Spell = 1, First = { 500, 2000, 4500 }, OnOthers = 3, Health = { 26.5f, 0, 0 }, FightsWithout = 1, WithoutMs = { without } }).Cast, Is.EqualTo(expected));

    [Test]
    public void OnlyAtLowHealthIsNoTimer()
    {
        var plan = Plan(new CombatObservation { Spell = 1, First = { 5000, 9000, 12000 }, OnSelf = 3, Health = { 32, 4, 45 } }, Other(5, CombatCast.Timed, CombatTarget.Self));
        Assert.That((plan.Cast, plan.HealthPct), Is.EqualTo((CombatCast.LowHealth, 45)));
    }

    [Test]
    public void ASpellOfFewFightsIsNoted()
    {
        Plan(new CombatObservation { Spell = 1, First = { 1500 }, OnOthers = 1, FightsWith = 1, FightsWithout = 5 });
        Assert.That(notes, Has.Some.Contains("1 of 6 fights"));
    }

    /// <summary>One pause of 3.6 s tells 5 s at most. A longer silence is a longer pause, a very long one another phase.</summary>
    [TestCase(6000, 5000)]
    [TestCase(12300, 12500)]
    [TestCase(80000, 5000)]
    public void ASilenceMakesTheOnlyPauseLonger(int silence, int repeatMax)
    {
        var plan = Plan(new CombatObservation { Spell = 1, First = { 4000 }, Repeat = { 3600 }, OnOthers = 2, LongestWithout = silence, LongestWhileCasting = silence });
        Assert.That(plan.RepeatMax, Is.EqualTo(repeatMax));
    }

    /// <summary>The scripts of the others cast it every 10 - 14 s.</summary>
    [TestCase(18_000, 10_000, 18_000, Description = "the creature can have been busy")]
    [TestCase(40_000, 30_000, 50_000, Description = "their timer would have come twice until then")]
    public void OnePauseFarLongerThanTheOnesOfOthersIsAnotherTimer(int pause, int min, int max)
    {
        var seen = new CombatObservation { Spell = 1, NeedsEnemy = true, OnVictim = 2, FightsWith = 3 };
        seen.First.AddRange([1000, 2000, 3000]);
        seen.Repeat.Add(pause);
        var plan = Plan(seen, Other(5, CombatCast.Timed));
        Assert.That((plan.RepeatMin, plan.RepeatMax), Is.EqualTo((min, max)));
    }

    [Test]
    public void SeenOnceRepeatsWithAGuess()
    {
        var plan = Plan(new CombatObservation { Spell = 1, First = { 4000 }, OnOthers = 1, LongestWithout = 12000 });
        Assert.That((plan.Cast, plan.Target, plan.FirstMin, plan.FirstMax), Is.EqualTo((CombatCast.Timed, CombatTarget.Victim, 3000, 5000)));
        Assert.That((plan.RepeatMin, plan.RepeatMax), Is.EqualTo((12000, 20000)));
        Assert.That(notes, Has.Some.Contains("guess"));
    }

    [Test]
    public void LongFightWithoutAnotherCastIsOnce()
    {
        var plan = Plan(new CombatObservation { Spell = 1, First = { 4000 }, OnOthers = 1, LongestWithout = 90000 });
        Assert.That((plan.RepeatMin, plan.RepeatMax), Is.EqualTo((0, 0)));
    }

    [TestCase(60740, 61443, 60000, Description = "the same pause twice is no accident")]
    [TestCase(40000, 61443, 10000)]
    public void TheScriptsOfOthersDoNotShortenARegularPause(int one, int other, int atLeast)
    {
        var spell = Plan(new CombatObservation { Spell = 1, First = { 0, 500, 700 }, Repeat = { one, other }, OnSelf = 5, LongestWithout = other, LongestWhileCasting = other }, Other(10, CombatCast.Timed));
        Assert.That(spell.RepeatMin, Is.GreaterThanOrEqualTo(atLeast));
        Assert.That(spell.RepeatMin < 40000, Is.EqualTo(atLeast < 40000));
    }

    [Test]
    public void ManySamplesAreUsedWithALittleBefore()
    {
        var plan = Plan(new CombatObservation { Spell = 1, First = { 2000, 3000, 2600 }, Repeat = { 8100, 9000, 8700, 8400, 60000 }, OnOthers = 8 }, Other(5, CombatCast.Timed));
        Assert.That((plan.FirstMin, plan.FirstMax, plan.RepeatMin, plan.RepeatMax), Is.EqualTo((1500, 3000, 7500, 9000)), "the one long pause is left out, and the shortest one can be shorter");
    }

    [Test]
    public void ScriptsOfOthersTellTheRest()
    {
        var plan = Plan(new CombatObservation { Spell = 1, First = { 6000 }, OnOthers = 1 },
            Other(5, CombatCast.Timed, CombatTarget.RandomEnemy), Other(6, CombatCast.Timed, CombatTarget.RandomEnemy), Other(7, CombatCast.Aggro));
        Assert.That((plan.Cast, plan.Target), Is.EqualTo((CombatCast.Timed, CombatTarget.RandomEnemy)));
        Assert.That((plan.FirstMin, plan.FirstMax, plan.RepeatMin, plan.RepeatMax), Is.EqualTo((1000, 6000, 10000, 14000)));
        Assert.That(notes, Has.Some.Contains("the repeat time is the one of the other scripts"));
    }

    [TestCase(76.1f, 75)]
    [TestCase(90f, 80)]
    public void HealthWhichItHadLongBeforeIsNoReason(float before, int expected)
    {
        var others = new[] { Other(5, CombatCast.LowHealth, CombatTarget.Self, 80), Other(6, CombatCast.LowHealth, CombatTarget.Self, 80) };
        var plan = Plan(new CombatObservation { Spell = 1, First = { 6000 }, OnSelf = 1, Health = { 65 }, HealthBefore = { before }, IsAroundCaster = true }, others);
        Assert.That((plan.Cast, plan.HealthPct), Is.EqualTo((CombatCast.LowHealth, expected)));
    }

    [TestCase(5f, 1)]
    [TestCase(60f, 0)]
    public void ACastLongAfterTheHealthWasLowIsTold(float before, int expected)
    {
        Plan(new CombatObservation { Spell = 1, First = { 6000, 7000, 8000 }, OnSelf = 3, Health = { 8, 9, 10 }, HealthBefore = { before, before }, IsHeal = true });
        Assert.That(notes.Count(n => n.Contains("the health alone does not start it")), Is.EqualTo(expected));
    }

    [TestCase(1, 0, CombatCast.FriendWithoutBuff)]
    [TestCase(0, 1, CombatCast.Timed)]
    public void AShieldForAFriendIsNoTimer(int onOthers, int onSelf, CombatCast expected)
    {
        var plan = Plan(new CombatObservation { Spell = 1, First = { 5234 }, OnOthers = onOthers, OnSelf = onSelf, IsForFriends = true }, Other(5, CombatCast.Timed, CombatTarget.Self), Other(6, CombatCast.Timed, CombatTarget.Self));
        Assert.That((plan.Cast, plan.Target), Is.EqualTo((expected, onOthers > 0 ? CombatTarget.Friend : CombatTarget.Self)));
    }

    [Test]
    public void HealthOfOthersMustFitWhatWasSeen()
    {
        var others = new[] { Other(5, CombatCast.LowHealth, CombatTarget.Self, 30), Other(6, CombatCast.LowHealth, CombatTarget.Self, 30) };
        var low = Plan(new CombatObservation { Spell = 1, First = { 6000 }, OnSelf = 1, Health = { 25 }, IsAroundCaster = true }, others);
        Assert.That((low.Cast, low.HealthPct, low.Target), Is.EqualTo((CombatCast.LowHealth, 30, CombatTarget.Self)));

        var healthy = Plan(new CombatObservation { Spell = 1, First = { 6000 }, OnSelf = 1, Health = { 95 }, IsAroundCaster = true }, others);
        Assert.That(healthy.Cast, Is.EqualTo(CombatCast.Timed));
    }

    [Test]
    public void AlwaysAtLowHealth()
    {
        var plan = Plan(new CombatObservation { Spell = 1, First = { 6000, 9000, 12000 }, OnSelf = 3, Health = { 25, 28.5f, 12 }, IsAroundCaster = true });
        Assert.That((plan.Cast, plan.HealthPct, plan.RepeatMax), Is.EqualTo((CombatCast.LowHealth, 30, 0)));
    }

    [Test]
    public void HealsAreForFriends()
    {
        var plan = Plan(new CombatObservation { Spell = 1, First = { 6000 }, OnOthers = 1, IsHeal = true, IsForFriends = true });
        Assert.That((plan.Cast, plan.Target, plan.HealthPct), Is.EqualTo((CombatCast.HurtFriend, CombatTarget.Friend, 50)));
        Assert.That(Plan(new CombatObservation { Spell = 1, First = { 6000 }, OnOthers = 1, IsHeal = true, IsForFriends = true, HealthOfOthers = { 74 } }).HealthPct, Is.EqualTo(75), "the only one seen has to fit");
        Assert.That(Plan(new CombatObservation { Spell = 1, First = { 6000 }, OnOthers = 1, IsForFriends = true }).Cast, Is.EqualTo(CombatCast.FriendWithoutBuff));
    }

    [Test]
    public void CasterStaysAway()
    {
        var plan = Plan(new CombatObservation { Spell = 1, First = { 200 }, Repeat = { 2400, 2500, 3100 }, OnOthers = 4, IsShot = true });
        Assert.That((plan.Cast, plan.IsMainSpell, plan.RangeMax, plan.RepeatMin, plan.RepeatMax), Is.EqualTo((CombatCast.Range, true, 40, 2000, 3500)));
    }

    [TestCase(2000, true)]
    [TestCase(20000, false, Description = "it would only stand there in the pauses")]
    public void WhoCastsRarelyFightsInMelee(int repeat, bool isMain)
    {
        var seen = new CombatObservation { Spell = 1, First = { 200 }, Repeat = { repeat, repeat, repeat }, OnOthers = 4, IsShot = true };
        var other = Other(5, CombatCast.Range);
        Assert.That(Plan(seen, other with { Cast = other.Cast with { IsMainSpell = true, RangeMax = 30 } }).IsMainSpell, Is.EqualTo(isMain));
    }

    [TestCase(new[] { 3500, 4000, 6000, 8000, 10000 }, CombatCast.Timed)]
    [TestCase(new[] { 0, 4000, 6000, 8000, 10000 }, CombatCast.Range, Description = "one fight began with it")]
    [TestCase(new[] { 3500, 4000 }, CombatCast.Range, Description = "too few to tell")]
    public void WhatNeverOpensAFightDoesNotWaitForTheRange(int[] first, CombatCast cast)
    {
        var seen = new CombatObservation { Spell = 1, OnOthers = first.Length };
        seen.First.AddRange(first);
        Assert.That(Plan(seen, Other(5, CombatCast.Range), Other(6, CombatCast.Range)).Cast, Is.EqualTo(cast));
    }

    [TestCase(24000, CombatCast.Timed)]
    [TestCase(5000, CombatCast.Range)]
    public void ARangeWithoutAMinimumIsNoReasonToComeLate(int latest, CombatCast expected)
    {
        var other = Other(5, CombatCast.Range);
        var plan = Plan(new CombatObservation { Spell = 1, First = { 2400, 4000, latest }, OnOthers = 3 }, other with { Cast = other.Cast with { RangeMax = 30 } });
        Assert.That((plan.Cast, plan.FirstMax > 0), Is.EqualTo((expected, expected == CombatCast.Timed)));
    }

    [Test]
    public void SpellsAroundTheCasterNeedNoVictim()
    {
        Assert.That(Plan(new CombatObservation { Spell = 1, First = { 6000 }, OnOthers = 1, IsAroundCaster = true }, Other(5, CombatCast.Timed)).Target, Is.EqualTo(CombatTarget.Self));
    }

    [Test]
    public void TheRepeatOfOthersIsNotTakenAgainstTheSniff()
    {
        var often = new CombatPrecedent(5, new CombatSpell { Spell = 1, Cast = CombatCast.Timed, RepeatMin = 2000, RepeatMax = 3000 });
        CombatSpell After(int withoutCast) => Plan(new CombatObservation { Spell = 1, First = { 6000 }, OnOthers = 1, LongestWithout = withoutCast }, often);
        Assert.That(After(4000).RepeatMax, Is.EqualTo(3000));
        Assert.That(After(33000).RepeatMin, Is.GreaterThanOrEqualTo(33000));
    }

    [Test]
    public void AHealOfItselfAndOfFriendsIsTwoEvents()
    {
        var seen = new CombatObservation { Spell = 1, IsHeal = true, IsForFriends = true, OnSelf = 3, OnOthers = 2, HealthOnSelf = { 20, 30, 45 } };
        Assert.That(seen.HasSides);
        seen.Sides = new HealSides(new CombatObservation { Spell = 1, IsHeal = true, IsForFriends = true, OnSelf = 3, Health = { 20, 30, 45 } },
            new CombatObservation { Spell = 1, IsHeal = true, IsForFriends = true, OnOthers = 2, Health = { 90, 95 } });
        var plans = CombatPlanner.PlanAll(seen, [new CombatPrecedent(5, new CombatSpell { Spell = 1, Cast = CombatCast.HurtFriend, Target = CombatTarget.Friend, HealthPct = 60 })], notes, "Heal");
        Assert.That(plans.Select(p => (p.Cast, p.Target, p.HealthPct)), Is.EqualTo(new[]
        {
            (CombatCast.LowHealth, CombatTarget.Self, 45), (CombatCast.HurtFriend, CombatTarget.Friend, 60)
        }));
    }

    /// <summary>The others cast it more often than this creature did.</summary>
    [TestCase(12000, 10000, 14000)]
    [TestCase(20000, 15000, 25000)]
    public void TheTimesOfOthersHaveToFit(int longestWithout, int expectedMin, int expectedMax)
    {
        var plan = Plan(new CombatObservation { Spell = 1, First = { 2000 }, OnOthers = 1, LongestWithout = longestWithout }, Other(5, CombatCast.Timed));
        Assert.That((plan.RepeatMin, plan.RepeatMax), Is.EqualTo((expectedMin, expectedMax)));
    }

    [TestCase(192000, 22500)]
    [TestCase(40000, 40000)]
    public void FirstCastsAtAnyTimeAreNoTimer(int last, int expectedMax)
    {
        var plan = Plan(new CombatObservation { Spell = 1, OnOthers = 4, First = { 4000, 30000, 36000, last }, Repeat = { 12000 } });
        Assert.That((plan.FirstMin, plan.FirstMax), Is.EqualTo((2500, expectedMax)));
        Assert.That(notes.Exists(n => n.Contains("too different for a timer")), Is.EqualTo(last != expectedMax));
    }

    [TestCase(7500, CombatCast.Timed)]
    [TestCase(19000, CombatCast.LowHealth)]
    public void AlwaysAtTheSameTimeIsATimer(int last, CombatCast expected)
    {
        var seen = new CombatObservation { Spell = 1, OnSelf = 5, First = { 6100, 6100, 6300, 7000, last }, Health = { 48, 22, 30, 35, 41 } };
        Assert.That(Plan(seen).Cast, Is.EqualTo(expected));
    }

    [TestCase(1, false, 1)]
    [TestCase(1, true, 0, Description = "a heal at low health needs no other reason")]
    [TestCase(3, false, 0)]
    public void LowHealthWhichWasSeenOnceIsAGuess(int casts, bool isHeal, int expected)
    {
        var seen = new CombatObservation { Spell = 1, IsHeal = isHeal, OnSelf = casts };
        for (var i = 0; i < casts; i++)
        {
            seen.Health.Add(4);
            seen.First.Add(20000);
        }
        Assert.That(Plan(seen).Cast, Is.EqualTo(CombatCast.LowHealth));
        Assert.That(notes.Count(n => n.Contains("a guess")), Is.EqualTo(expected));
    }

    /// <summary>A busy creature is late, but no timer is early.</summary>
    [TestCase(9700, 9500)]
    [TestCase(3000, 10500, Description = "something else")]
    public void TheShortestPauseBelongsToTheTimer(int shortest, int repeatMin)
    {
        var seen = new CombatObservation { Spell = 1, OnOthers = 14, First = { 4000, 5000, 6000 }, Repeat = { shortest } };
        seen.Repeat.AddRange(Enumerable.Range(0, 12).Select(i => 10700 + i * 100));
        Assert.That(Plan(seen).RepeatMin, Is.EqualTo(repeatMin));
    }
}
