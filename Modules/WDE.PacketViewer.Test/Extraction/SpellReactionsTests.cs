using System.Collections.Generic;
using System.Linq;
using NSubstitute;
using NUnit.Framework;
using WDE.Common.Services;
using WDE.PacketViewer.Extraction.Combat;
using WDE.PacketViewer.Extraction.Verification;
using WDE.PacketViewer.Mcp.SniffEvents;
using WowPacketParser.Proto;

namespace WDE.PacketViewer.Test.Extraction;

public class SpellReactionsTests
{
    /// <summary>The missile flies 30 yards.</summary>
    [TestCase(30f, 500, 700)]
    [TestCase(0f, 1500, 1700)]
    public void TheFlightOfTheMissileIsNoPause(float speed, int after, int until)
    {
        const uint entry = 1;
        var spells = Substitute.For<IDbcSpellService>();
        spells.GetMissileSpeed(Hit).Returns(speed);
        var record = new SpellReactions();
        var hits = new SpellHitObserver(new Dictionary<string, SniffObjectInfo> { ["a"] = new() { Entry = entry } }, _ => record, spells, withPlayers: false);
        hits.Add(new SniffEvent { Type = SniffEventType.Spawn, Guid = "caster", ObjectType = UniversalHighGuid.Creature, Position = [0, 0, 0] });
        hits.Add(new SniffEvent { Type = SniffEventType.Move, Guid = "a", ObjectType = UniversalHighGuid.Creature, From = [30, 90, 0], Position = [30, 0, 0], DurationMs = 5000 });
        for (int i = 1; i < 4; ++i)
        {
            hits.Add(new SniffEvent { TimeMs = i * 60000, Type = SniffEventType.SpellCast, Guid = "caster", ObjectType = UniversalHighGuid.Creature, Spell = Hit, Target = "a" });
            record.AddCast("a", Answer, i * 60000 + 1400 + i * 100);
        }
        Assert.That(record.Find().Single().After, Is.EqualTo(new TimeRange(after, until)));
    }

    private const uint Hit = 1, Answer = 2;

    [TestCase("caster", 1)]
    [TestCase("a", 0, Description = "its own aura is no hit of another one")]
    public void AnAuraOfAnotherCreatureIsAHit(string caster, int reactions)
    {
        var record = new SpellReactions();
        var objects = new Dictionary<string, SniffObjectInfo> { ["a"] = new() { Entry = 1, ObjectType = UniversalHighGuid.Creature }, ["caster"] = new() { Entry = 2, ObjectType = UniversalHighGuid.Creature } };
        var hits = new SpellHitObserver(objects, entry => entry == 1 ? record : null, Substitute.For<IDbcSpellService>(), withPlayers: false);
        for (int i = 1; i < 6; ++i)
        {
            hits.Add(new SniffEvent { TimeMs = i * 60000, Type = SniffEventType.AuraApplied, Guid = "a", ObjectType = UniversalHighGuid.Creature, Spell = Hit, Target = caster });
            record.AddCast("a", Answer, i * 60000);
        }
        Assert.That(record.Find().Count(), Is.EqualTo(reactions));
    }

    /// <summary>The next one is thrown before the last one lands.</summary>
    [TestCase(0, 2)]
    [TestCase(900, 0, Description = "not in the moment of the hit")]
    public void TwoSpellsCanHaveTheSameAnswer(int after, int reactions)
    {
        const uint boulder = 5, tree = 6;
        var record = new SpellReactions();
        for (int i = 0; i < 12; ++i)
        {
            record.AddHit("a", i % 2 == 0 ? boulder : tree, i * 20000, 5000);
            record.AddHit("a", i % 2 == 0 ? boulder : tree, i * 20000 + 3000, 5000);
            record.AddCast("a", Answer, i * 20000 + 5000 + after);
            record.AddCast("a", Answer, i * 20000 + 8000 + after);
        }
        Assert.That(record.FindInTheMoment(Answer).Select(r => (r.To, r.Count)), Is.EqualTo(new[] { (boulder, 12), (tree, 12) }.Take(reactions)));
    }

    [TestCase(12, 7, true, Description = "who hit it before was out of sight")]
    [TestCase(12, 12, false)]
    [TestCase(8, 5, false, Description = "too few to know it")]
    public void EveryHitHasItsCast(int answers, int others, bool isAnswer)
    {
        var record = new SpellReactions();
        for (int i = 0; i < answers; ++i)
        {
            record.AddHit("a", Hit, i * 60000, 2500);
            record.AddCast("a", Answer, i * 60000 + 2500);
        }
        for (int i = 0; i < others; ++i)
            record.AddCast("b", Answer, i * 60000);
        Assert.That(record.FindInTheMoment(Answer).Any(), Is.EqualTo(isAnswer));
    }

    /// <summary>The caster is somewhere else than the client was told: the answers come before the missile could be there.</summary>
    [TestCase(12, 1)]
    [TestCase(5, 0, Description = "too few to know it without the times")]
    public void TheFlightCanBeUnknown(int answers, int reactions)
    {
        var record = new SpellReactions();
        for (int i = 0; i < answers; ++i)
        {
            record.AddHit("a", Hit, i * 60000, 4000);
            record.AddCast("a", Answer, i * 60000 + 1000 + i * 100);
        }
        var found = record.Find().ToList();
        Assert.That(found.Count, Is.EqualTo(reactions));
        Assert.That(found.All(r => r.After == default && r.SinceLaunch == new TimeRange(1000, 900 + answers * 100)));
    }

    [TestCase(2000, 1)]
    [TestCase(0, 0, Description = "without a missile an answer comes always after the same time")]
    public void TheFlightOfAnItemCanTakeAnyTime(int longestMs, int reactions)
    {
        var record = new SpellReactions();
        for (int i = 0; i < 4; ++i)
        {
            record.AddItem("a", Hit, i * 60000, longestMs > 0 ? null : 0, longestMs);
            record.AddCast("a", Answer, i * 60000 + i * 600);
        }
        Assert.That(record.Find().Count(), Is.EqualTo(reactions));
    }

    [TestCase(false, 1)]
    [TestCase(true, 0, Description = "once without the answer")]
    public void AStepOfAnAnswer(bool isAlsoAlone, int steps)
    {
        const uint step = 3;
        var record = new SpellReactions();
        for (int i = 0; i < 3; ++i)
        {
            record.AddCast("a", Answer, i * 60000);
            record.AddCast("a", step, i * 60000 + 1000 + i * 100);
        }
        if (isAlsoAlone)
            record.AddCast("b", step, 500000);
        Assert.That(record.StepsAfter([Answer], [step]), Is.EqualTo(Enumerable.Repeat(new SpellStep(step, Answer, new TimeRange(1000, 1200), 3), steps)));
    }

    [TestCase(200, 1)]
    [TestCase(900, 0, Description = "such a long wait has to be exact")]
    public void AStepCanComeLater(int spread, int steps)
    {
        const uint step = 3;
        var record = new SpellReactions();
        for (int i = 0; i < 4; ++i)
        {
            record.AddCast("a", Answer, i * 60000);
            // (the last one was out of sight)
            if (i < 3)
                record.AddCast("a", step, i * 60000 + 5300 + i * spread / 2);
        }
        Assert.That(record.StepsAfter([Answer], [step]), Has.Count.EqualTo(steps));
    }

    [TestCase(Hit, false)]
    [TestCase(Answer, true)]
    public void ASpellWhichAnswersItselfIsNotDrafted(uint answer, bool isDrafted)
    {
        var spells = Substitute.For<IDbcSpellService>();
        Assert.That(new AmbientAnswer(new SpellReaction(answer, Hit, new TimeRange(2000, 3500), 28, HitSource.Creature, 28, 28), new AmbientObservation()).IsOfScript(spells), Is.EqualTo(isDrafted));
    }

    [TestCase(3, 3, 0, 1)]
    [TestCase(2, 2, 0, 0)]
    [TestCase(9, 3, 0, 0)]
    [TestCase(3, 3, 1, 0)]
    public void WhatAlwaysFollowsAHitAnswersToIt(int hits, int answered, int alone, int reactions)
    {
        var record = new SpellReactions();
        for (int i = 0; i < hits; ++i)
        {
            record.AddHit("a", Hit, i * 60000);
            if (i < answered)
                record.AddCast("a", Answer, i * 60000 + 1000);
        }
        for (int i = 0; i < alone; ++i)
            record.AddCast("b", Answer, i);
        Assert.That(record.Find().Count(r => r.Spell == Answer && r.To == Hit), Is.EqualTo(reactions));
    }

    [TestCase(15, 9, 0, 1)]
    [TestCase(15, 9, 500, 0, Description = "a timer comes that soon by chance")]
    [TestCase(18, 5, 0, 0, Description = "most hits have no answer")]
    [TestCase(6, 3, 0, 0, Description = "too few to know it")]
    public void NoTimerComesInTheMomentOfAHit(int hits, int answered, int afterMs, int reactions)
    {
        var record = new SpellReactions();
        for (int i = 0; i < hits; ++i)
        {
            record.AddHit("a", Hit, i * 60000);
            if (i < answered)
                record.AddCast("a", Answer, i * 60000 + afterMs);
        }
        Assert.That(record.Find().Count(), Is.EqualTo(reactions));
    }

    [TestCase(12, 12, 3, 1)]
    [TestCase(12, 11, 3, 0, Description = "a hit without an answer")]
    [TestCase(12, 12, 4, 0, Description = "too many come on their own")]
    [TestCase(5, 5, 1, 0, Description = "too few to know it")]
    public void WhoHitItCanBeOutOfSight(int hits, int answered, int alone, int reactions)
    {
        var record = new SpellReactions();
        for (int i = 0; i < hits; ++i)
        {
            record.AddHit("a", Hit, i * 60000);
            if (i < answered)
                record.AddCast("a", Answer, i * 60000 + 300 + i * 180);
        }
        for (int i = 0; i < alone; ++i)
            record.AddCast("b", Answer, i * 60000);
        var found = record.Find().ToList();
        Assert.That(found.Count, Is.EqualTo(reactions));
        Assert.That(found.All(r => r.Unexplained == alone && !r.GoesOn));
    }

    [TestCase(1, false)]
    [TestCase(3, true)]
    public void SomeAnswersGoOn(int casts, bool goesOn)
    {
        var record = new SpellReactions();
        for (int i = 0; i < 4; ++i)
        {
            record.AddHit("a", Hit, i * 60000);
            for (int c = 0; c < casts; ++c)
                record.AddCast("a", Answer, i * 60000 + 1000 + c * 2000);
        }
        Assert.That(record.Find().Single(r => r.Spell == Answer).GoesOn, Is.EqualTo(goesOn));
    }

    [TestCase(1, 0, 1)]
    [TestCase(2, 0, 1)]
    [TestCase(1, 1, 0)]
    public void OneClickOfAPlayerIsEnough(int clicks, int alone, int reactions)
    {
        var record = new SpellReactions();
        for (int i = 0; i < clicks; ++i)
        {
            record.AddClick("a", Hit, i * 60000);
            record.AddCast("a", Answer, i * 60000 + 100);
        }
        for (int i = 0; i < alone; ++i)
            record.AddCast("b", Answer, i);
        Assert.That(record.Find().Count(r => r.ByClick), Is.EqualTo(reactions));
    }

    [TestCase(2, 0, 1)]
    [TestCase(1, 0, 0, Description = "once can be an accident")]
    [TestCase(3, 1000, 0, Description = "a player casts all the time")]
    public void OnlyTheSameMomentAnswersToAPlayer(int hits, int afterMs, int reactions)
    {
        var record = new SpellReactions();
        for (int i = 0; i < hits; ++i)
        {
            record.AddHitOfPlayer("a", Hit, i * 60000);
            record.AddCast("a", Answer, i * 60000 + afterMs);
        }
        Assert.That(record.Find().Count(r => r.Source == HitSource.Player), Is.EqualTo(reactions));
    }

    [TestCase(20, 1, 1)]
    [TestCase(20, 3, 0)]
    [TestCase(5, 0, 0)]
    public void ManyAnswersCanComeAfterAnyTime(int answered, int alone, int reactions)
    {
        var record = new SpellReactions();
        for (int i = 0; i < answered; ++i)
        {
            record.AddHit("a", Hit, i * 60000);
            record.AddHit("a", Hit, i * 60000 + 100);
            record.AddCast("a", Answer, i * 60000 + 900 + i % 5 * 800);
        }
        for (int i = 0; i < alone; ++i)
            record.AddCast("b", Answer, i);
        Assert.That(record.Find().Count(r => r.Spell == Answer && r.To == Hit), Is.EqualTo(reactions));
    }

    [Test]
    public void WhatItCastsAllTheTimeAnswersToNothing()
    {
        var record = new SpellReactions();
        for (int time = 0; time < 60000; time += 1200)
        {
            if (time % 12000 == 0)
                record.AddHit("a", Hit, time);
            record.AddCast("a", Answer, time + 500);
        }
        Assert.That(record.Find(), Is.Empty);
    }

    [TestCase(1000, 1000, 7000, 1, Description = "the casts after the first belong to it")]
    [TestCase(1000, 1000, 20000, 0, Description = "too late for that")]
    [TestCase(100, 2900, 5000, 0, Description = "a timer comes at any time")]
    public void ItCanAnswerMoreThanOnce(int firstMs, int otherFirstMs, int againMs, int reactions)
    {
        var record = new SpellReactions();
        for (int i = 0; i < 4; ++i)
        {
            var hit = i * 60000;
            record.AddHit("a", Hit, hit);
            record.AddCast("a", Answer, hit + (i % 2 == 0 ? firstMs : otherFirstMs));
            record.AddCast("a", Answer, hit + againMs);
        }
        Assert.That(record.Find().Count(), Is.EqualTo(reactions));
    }

    [TestCase(SniffEventType.SpellCast, false, Description = "a player in a fight")]
    [TestCase(SniffEventType.SpellCast, true, Description = "a creature which a player controls")]
    [TestCase(SniffEventType.AuraApplied, false)]
    public void AHitOfAnybodyIsKnown(SniffEventType type, bool ofCreature)
    {
        var record = new SpellReactions();
        var hits = new SpellHitObserver(new Dictionary<string, SniffObjectInfo> { ["a"] = new() { Entry = 7 } }, _ => record, Substitute.For<IDbcSpellService>(), withPlayers: true);
        var isAura = type == SniffEventType.AuraApplied;
        hits.Add(new SniffEvent
        {
            Type = type, Spell = Hit, ByPlayer = true, InCombat = true, Guid = isAura ? "a" : "b", Target = isAura ? null : "a",
            ObjectType = ofCreature ? UniversalHighGuid.Creature : UniversalHighGuid.Player
        });
        Assert.That(record.WasHitBy(Hit));
        Assert.That(record.WasHitBy(Answer), Is.False);
    }

    /// <summary>It casts again and again, always the same time after another creature.</summary>
    [TestCase(0, 0, 1)]
    [TestCase(300, 0, 0, Description = "it has its own timer")]
    [TestCase(0, 1, 0, Description = "it began before the first hit")]
    public void AnswersCanComeWithoutAPause(int drift, int alone, int reactions)
    {
        var record = new SpellReactions();
        for (int i = 0; i < alone; ++i)
            record.AddCast("a", Answer, i);
        for (int i = 1; i < 8; ++i)
        {
            record.AddHit("a", Hit, i * 1000);
            record.AddCast("a", Answer, i * 1000 + 500 + i % 3 * 50 + i % 2 * drift);
        }
        Assert.That(record.Find().Count(), Is.EqualTo(reactions));
    }

    [TestCase(1000, 1)]
    [TestCase(4000, 0, Description = "the missile was there long before")]
    public void OneItemIsEnough(int after, int reactions)
    {
        var spells = Substitute.For<IDbcSpellService>();
        spells.GetMissileSpeed(Hit).Returns(10);
        spells.GetSpellRange(Hit).Returns(new SpellRange(0, 20));
        var record = new SpellReactions();
        var hits = new SpellHitObserver(new Dictionary<string, SniffObjectInfo> { ["a"] = new() { Entry = 1 } }, _ => record, spells, withPlayers: false);
        hits.Add(new SniffEvent { Type = SniffEventType.PlayerUseItem, Spell = Hit });
        hits.Add(new SniffEvent { TimeMs = 100, Type = SniffEventType.SpellCast, Guid = "player", ObjectType = UniversalHighGuid.Player, Spell = Hit, Target = "a" });
        record.AddCast("a", Answer, 100 + after);
        Assert.That(record.Find().Count(r => r.Source == HitSource.Item && r.SinceLaunch == new TimeRange(after, after)), Is.EqualTo(reactions));
    }

    /// <summary>The next hit comes before the answer to the last one.</summary>
    [TestCase(0, 1)]
    [TestCase(400, 0, Description = "it has its own timer")]
    public void AnswersCanComeAfterTheNextHit(int drift, int reactions)
    {
        var record = new SpellReactions();
        for (int i = 0; i < 10; ++i)
        {
            record.AddHit("a", Hit, i * 1000 + i % 3 * 50);
            if (i > 0)
                record.AddCast("a", Answer, (i - 1) * 1000 + (i - 1) % 3 * 50 + 1200 + i % 2 * drift);
        }
        Assert.That(record.Find().Select(r => r.After), reactions == 0 ? Is.Empty : Is.EqualTo(new[] { new TimeRange(1200, 1200) }));
    }
}
