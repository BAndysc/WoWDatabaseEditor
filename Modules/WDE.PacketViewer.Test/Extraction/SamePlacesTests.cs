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
}
