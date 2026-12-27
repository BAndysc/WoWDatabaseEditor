using System;
using System.Linq;
using System.Numerics;
using NUnit.Framework;
using WDE.PacketViewer.Extraction.Movement;

namespace WDE.PacketViewer.Test.Extraction;

public class TrackBoundsTests
{
    [Test]
    public void NothingCloseToTheTrackIsLeftOut()
    {
        var random = new Random(1);
        Vector3 Place() => new(random.NextSingle() * 100, random.NextSingle() * 100, random.NextSingle() * 20);
        int leftOut = 0;
        for (int i = 0; i < 2000; ++i)
        {
            var points = Enumerable.Range(0, random.Next(1, 5)).Select(_ => new TrackPoint(Place())).ToList();
            var (place, limit) = (Place(), random.NextSingle() * 20);
            if (TrackBounds.Of(points).CanBeWithin(limit, place))
                continue;
            leftOut++;
            Assert.That(PatrolPathFinder.DistanceTo(points, place), Is.GreaterThan(limit));
        }
        Assert.That(leftOut, Is.GreaterThan(100));
    }

    [Test]
    public void NothingIsCloseToATrackWithoutPoints() => Assert.That(TrackBounds.Of([]).CanBeWithin(1000, Vector3.Zero), Is.False);
}
