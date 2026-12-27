using System.Linq;
using NUnit.Framework;
using WDE.PacketViewer.Extraction.Combat;

namespace WDE.PacketViewer.Test.Extraction;

public class SpellReactionsTests
{
    private const uint Hit = 1, Answer = 2;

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
}
