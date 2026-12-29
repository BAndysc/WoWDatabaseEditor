using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using NUnit.Framework;
using WDE.PacketViewer.Extraction.Formations;
using WDE.PacketViewer.Extraction.Movement;

namespace WDE.PacketViewer.Test.Extraction;

public class SideChangesTests
{
    private const float East = 0, West = MathF.PI;

    /// <summary>Goes east and west along a line; the left of the follower on each of the ways.</summary>
    private static List<SeenSide?> Walk(params float[] lefts) => [.. lefts.SelectMany((left, way) =>
        Enumerable.Range(0, 10).Select(i => (SeenSide?)new SeenSide(new Vector3(way % 2 == 0 ? i : 10 - i, 0, 0), way % 2 == 0 ? East : West, left)))];

    [Test]
    public void WhoStaysOnOneSideOfTheWayChangesTheSideOfTheLeader()
    {
        Assert.That(SideChanges.Find(Walk(2, -2, 2, -2))?.Left, Is.EqualTo(2).Or.EqualTo(-2));
        Assert.That(SideChanges.Find(Walk(2, 2, 2, 2)), Is.Null);
        Assert.That(SideChanges.Find(Walk(2, -2)), Is.Null, "once can be chance");
        Assert.That(SideChanges.Find(Walk(0.2f, -0.2f, 0.2f, -0.2f)), Is.Null, "it walks behind the leader");
        Assert.That(SideChanges.Find([.. Walk(2), null, .. Walk(-2), null, .. Walk(2), null, .. Walk(-2)]), Is.Null, "nobody saw how it changed");
    }

    /// <summary>The path begins in the middle, goes east first, and the follower stays in the north.</summary>
    [TestCase(8, East, 2)]
    [TestCase(8, West, -2)]
    [TestCase(-8, West, -2)]
    public void TheSideAtTheStartIsTheOneOfTheWayToTheFirstPoint(float x, float heading, float left)
    {
        TrackPoint[] points = [new(new(0, 0, 0)), new(new(10, 0, 0)), new(new(0, 0, 0)), new(new(-10, 0, 0))];
        var ends = PathEnds.Of(points);
        Assert.That(ends, Is.EqualTo(new PathEnds(1, 3)));
        Assert.That(SideChanges.LeftAtStart(points, ends!.Value, new SeenSide(new Vector3(x, 0, 0), heading, left)), Is.EqualTo(2));
    }

    [Test]
    public void ALoopHasNoEnds() => Assert.That(PathEnds.Of([new(new(0, 0, 0)), new(new(10, 0, 0)), new(new(10, 10, 0)), new(new(0, 10, 0))]), Is.Null);
}
