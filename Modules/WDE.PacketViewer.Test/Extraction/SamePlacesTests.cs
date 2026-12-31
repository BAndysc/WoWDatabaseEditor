using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using NUnit.Framework;
using WDE.PacketViewer.Processing.Processors;

namespace WDE.PacketViewer.Test.Extraction;

public class SamePlacesTests
{
    private static bool Returns(params float[] stops) => WaypointsProcessor.ReturnsToTheSamePlaces(stops.Select(x => new Vector2(x, 5)).ToList());

    [Test]
    public void WalkBetweenAFewPlacesIsNotRandom()
    {
        Assert.That(Returns(1, 9, 1.01f, 9, 1), Is.True);
        Assert.That(Returns(1, 9, 20, 1, 9, 20), Is.True);
        Assert.That(Returns(1, 9, 1, 9), Is.False, "too few to know");
        Assert.That(Returns(1, 9, 4, 7, 9, 3), Is.False, "once can be a chance");
    }

    [Test]
    public void PlacesOfASmallAreaAreCloseToEachOther()
    {
        // (all over half a yard, never twice at the same place)
        var stops = Enumerable.Range(1, 60).Select(i => new Vector2(i * 0.618f % 1, i * 0.414f % 1) / 2).ToList();
        Assert.That(WaypointsProcessor.ReturnsToTheSamePlaces(stops), Is.False);
    }

    [Test]
    public void ManyStopsComeCloseToEachOtherByChance()
    {
        // (often in the middle of a few yards)
        var random = new System.Random(1);
        var stops = Enumerable.Range(0, 140).Select(_ => new Vector2(random.NextSingle() * random.NextSingle(), random.NextSingle() * random.NextSingle()) * 4).ToList();
        Assert.That(WaypointsProcessor.ReturnsToTheSamePlaces(stops), Is.False);
    }

    [Test]
    public void AShortWayBetweenTheSamePlacesIsStillAWay()
    {
        var stops = Enumerable.Range(0, 60).Select(i => new Vector2(i % 3 * 0.3f, 5)).ToList();
        Assert.That(WaypointsProcessor.ReturnsToTheSamePlaces(stops), Is.True);
    }
}
