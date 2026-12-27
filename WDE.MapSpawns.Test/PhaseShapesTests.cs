using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using NUnit.Framework;
using WDE.MapSpawns.Models.Phases;

namespace WDE.MapSpawns.Test;

public class PhaseShapesTests
{
    [Test]
    public void Cluster_ChainsClosePoints()
    {
        var points = new[] { new Vector3(0, 0, 0), new Vector3(40, 0, 0), new Vector3(80, 0, 0), new Vector3(300, 0, 0), new Vector3(-41, 0, 0) };
        var clusters = PhaseShapes.Cluster(points, 45);
        Assert.That(clusters.Select(c => c.Count).OrderBy(c => c), Is.EqualTo(new[] { 1, 4 }));
    }

    [Test]
    public void Outline_OfOnePointIsACircleAroundIt()
    {
        var outline = PhaseShapes.Outline(new[] { new Vector3(10, 20, 5) }, 6, 5);
        Assert.That(outline[0], Is.EqualTo(outline[^1]));
        foreach (var point in outline)
        {
            Assert.That(Vector2.Distance(new Vector2(point.X, point.Y), new Vector2(10, 20)), Is.InRange(5.4f, 6.01f));
            Assert.That(point.Z, Is.EqualTo(5));
        }
    }

    [Test]
    public void Outline_IsAroundAllPointsWithSmallSteps()
    {
        var points = new[] { new Vector3(0, 0, 0), new Vector3(50, 0, 10), new Vector3(25, 40, 20), new Vector3(25, 10, 0) };
        var outline = PhaseShapes.Outline(points, 6, 5);
        for (int i = 1; i < outline.Count; i++)
            Assert.That(Vector2.Distance(new Vector2(outline[i].X, outline[i].Y), new Vector2(outline[i - 1].X, outline[i - 1].Y)), Is.LessThanOrEqualTo(5.01f));
        foreach (var point in points)
            Assert.That(outline.Min(o => Vector2.Distance(new Vector2(o.X, o.Y), new Vector2(point.X, point.Y))), Is.GreaterThan(5.4f));
        // the height of the closest spawn
        Assert.That(outline.OrderByDescending(o => o.Y).First().Z, Is.EqualTo(20));
    }

    [Test]
    public void Borders_AreLongLines()
    {
        // a rectangle of 3x2 squares
        var lines = PhaseShapes.Borders(6, (x, y) => x is >= 1 and < 4 && y is >= 2 and < 4);
        Assert.That(lines, Is.EquivalentTo(new[] { (1, 2, 4, 2), (1, 4, 4, 4), (1, 2, 1, 4), (4, 2, 4, 4) }));
    }

    [Test]
    public void Borders_NothingAtTheEdgeOfTheKnownWorld()
    {
        Assert.That(PhaseShapes.Borders(4, (_, _) => true), Is.Empty);
    }
}
