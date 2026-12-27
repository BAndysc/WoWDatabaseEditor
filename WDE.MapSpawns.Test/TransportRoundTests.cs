using System.Numerics;
using NUnit.Framework;
using WDE.MapRenderer.Managers.Transports;
using WDE.MpqReader.DBC;

namespace WDE.MapSpawns.Test;

public class TransportRoundTests
{
    // down for five seconds, up in ten, down for five more: a round of twenty seconds
    private static TransportRound Lift() => new(new[]
    {
        new TransportAnimationKey(1, 0, 0, 0, 0),
        new TransportAnimationKey(1, 5000, 0, 0, 0),
        new TransportAnimationKey(1, 15000, 0, 0, 40),
        new TransportAnimationKey(1, 20000, 0, 0, 0),
    });

    [Test]
    public void GoesStraightFromOneMomentToTheNext()
    {
        var lift = Lift();
        Assert.That(lift.Period, Is.EqualTo(20000));
        Assert.That(lift.GetPlace(2500), Is.EqualTo(Vector3.Zero));
        Assert.That(lift.GetPlace(10000).Z, Is.EqualTo(20).Within(0.001f));
        Assert.That(lift.GetPlace(15000).Z, Is.EqualTo(40).Within(0.001f));
        Assert.That(lift.GetPlace(17500).Z, Is.EqualTo(20).Within(0.001f));
    }

    [Test]
    public void AfterTheLastMomentTheRoundBeginsAnew()
    {
        var lift = Lift();
        Assert.That(lift.GetPlace(20000 + 10000).Z, Is.EqualTo(20).Within(0.001f));
        Assert.That(lift.GetPlace(20000.0 * 1000 + 17500).Z, Is.EqualTo(20).Within(0.001f));
        // the clock of the server ran before the sniff began
        Assert.That(lift.GetPlace(-2500).Z, Is.EqualTo(20).Within(0.001f));
    }

    [Test]
    public void WhatHasNoRoundStaysWhereItWasMade()
    {
        var none = new TransportRound(default);
        Assert.That(none.IsValid, Is.False);
        Assert.That(none.GetPlace(1234), Is.EqualTo(Vector3.Zero));
        var one = new TransportRound(new[] { new TransportAnimationKey(1, 0, 1, 2, 3) });
        Assert.That(one.IsValid, Is.False);
    }
}
