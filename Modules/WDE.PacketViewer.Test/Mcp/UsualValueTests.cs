using System;
using System.Linq;
using NUnit.Framework;
using WDE.PacketViewer.Mcp.SniffEvents;

namespace WDE.PacketViewer.Test.Mcp;

[FixtureLifeCycle(LifeCycle.InstancePerTestCase)]
public class UsualValueTests
{
    private const uint Kneel = 8, Stand = 0;
    private static readonly DateTime Start = new(2010, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    private readonly UsualValue value = new();

    [TestCase(1, Kneel, Description = "the server is late")]
    [TestCase(30, null, Description = "it does one after the other")]
    public void AChangeAtOnceIsTheRealValue(int seconds, uint? expected)
    {
        var usual = new UsualValue();
        usual.See(Stand, Start);
        usual.Change(Kneel, Start.AddSeconds(seconds));
        Assert.That(usual.Usual, Is.EqualTo(expected));
    }

    [Test]
    public void WhatAPlayerMakesItDoIsNotItsOwn()
    {
        var usual = new UsualValue();
        usual.See(Kneel, Start);
        usual.Settle();
        usual.Change(Stand, Start.AddSeconds(1));
        Assert.That(usual.Usual, Is.EqualTo(Kneel));
    }

    [Test]
    public void AScriptSwitchesWhatComesBack()
    {
        value.See(Kneel, Start);
        value.Change(Stand, Start.AddSeconds(5));
        Assert.That(value.Switched, Is.Empty);
        Assert.That(value.Had(Kneel), Is.True);
        Assert.That(value.Had(Stand), Is.False, "it came into sight without");
        value.Change(Kneel, Start.AddSeconds(15));
        Assert.That(value.Switched, Is.EquivalentTo(new[] { Kneel, Stand }));
    }

    [TestCase(1, false, Description = "e.g. all listen to a talk, and go on to work")]
    [TestCase(2, true)]
    public void WhoIsNearlyAlwaysSeenInAPoseHasItAsItsOwn(int breaks, bool isSwitched)
    {
        for (int i = 0; i < 5; ++i)
            value.See(Kneel, Start.AddMinutes(i));
        for (int i = 0; i < breaks; ++i)
        {
            value.Change(Stand, Start.AddMinutes(10 + 2 * i));
            value.Change(Kneel, Start.AddMinutes(11 + 2 * i));
        }
        Assert.That(value.Switched.Contains(Kneel), Is.EqualTo(isSwitched));
    }

    [Test]
    public void OnceIsOnlyAMoment()
    {
        value.See(Stand, Start);
        Assert.That(value.Usual, Is.EqualTo(Stand));
        for (int i = 1; i <= 3; ++i)
            value.See(Kneel, Start.AddMinutes(i));
        Assert.That(value.Usual, Is.EqualTo(Kneel));
        value.See(Stand, Start.AddMinutes(5));
        Assert.That(value.Usual, Is.Null);
    }

    [TestCase(1, false, Description = "the server told it a moment late")]
    [TestCase(5, true)]
    public void WhatItGotInSightBeganThen(int seconds, bool began)
    {
        var value = new UsualValue();
        var time = new DateTime(2020, 1, 1);
        value.See(0, time);
        value.Change(133, time.AddSeconds(seconds));
        Assert.That(value.Began(133), Is.EqualTo(began));
        Assert.That(value.Began(0), Is.False);
    }
}
