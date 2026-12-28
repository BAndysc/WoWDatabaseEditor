using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using WDE.PacketViewer.Processing.Processors.Utils;
using WowPacketParser.Proto;

namespace WDE.PacketViewer.Test.Utils;

public class InterruptedSplineTests
{
    private static Vec3 At(float x, float y = 0) => new() { X = x, Y = y };

    private static List<Vec3> Way => [At(10), At(20), At(30), At(40)];

    [TestCase(12, 0.6, new float[] { 10, 12 }, Description = "it stopped soon and stood there")]
    [TestCase(25, 0.6, new float[] { 10, 20, 25 })]
    [TestCase(500, 0.6, new float[] { 10, 20, 500 }, Description = "it is somewhere else: the time has to tell")]
    public void WhatIsBehindThePlaceIsLeftOut(float place, double done, float[] left)
    {
        var points = Way;
        Assert.That(InterruptedSpline.Cut(At(0), points, At(place), done), Is.True);
        Assert.That(points.Select(p => p.X), Is.EqualTo(left));
    }

    [Test]
    public void TheWholeWayStays()
    {
        var points = Way;
        Assert.That(InterruptedSpline.Cut(At(0), points, At(40), 1), Is.False);
        Assert.That(points, Has.Count.EqualTo(4));
    }

    [TestCase(0.1, 1)]
    [TestCase(0.9, 5)]
    public void TheTimeTellsWhichOfTheSamePlacesItIs(double done, int count)
    {
        List<Vec3> points = [At(20), At(20, 5), At(0, 5), At(0), At(20)];
        InterruptedSpline.Cut(At(0), points, At(10), done);
        Assert.That(points, Has.Count.EqualTo(count));
    }
}
