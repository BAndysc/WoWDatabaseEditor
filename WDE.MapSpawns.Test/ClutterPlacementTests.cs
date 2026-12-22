using System.Collections.Generic;
using System.Numerics;
using NUnit.Framework;
using WDE.MapRenderer.Managers.Clutter;

namespace WDE.MapSpawns.Test;

public class ClutterPlacementTests
{
    [TestCase(0, 0, 1)]
    [TestCase(0, 1, 2)]
    [TestCase(1, 0, 3)]
    [TestCase(1, 1, 4)]
    [TestCase(0.5f, 0.5f, 10)]
    [TestCase(0, 0.5f, 1.5f)]
    [TestCase(0.5f, 0, 2)]
    [TestCase(0.5f, 1, 3)]
    [TestCase(1, 0.5f, 3.5f)]
    [TestCase(0.25f, 0.5f, 5.75f)]
    public void Height_FollowsTheTerrainTriangles(float row, float column, float expected)
    {
        Assert.That(ClutterPlacement.GetHeight(10, 1, 2, 3, 4, row, column, out _), Is.EqualTo(expected).Within(0.001f));
    }

    [Test]
    public void Normal_IsStraightUpOnFlatGround()
    {
        ClutterPlacement.GetHeight(5, 5, 5, 5, 5, 0.2f, 0.7f, out var normal);
        Assert.That(normal, Is.EqualTo(Vector3.UnitZ));
    }

    [Test]
    public void Normal_LeansAwayFromTheHigherSide()
    {
        // rows go towards smaller X, so ground rising with rows leans towards bigger X
        ClutterPlacement.GetHeight(1, 0, 0, 2, 2, 0.5f, 0.1f, out var normal);
        Assert.That(normal.X, Is.GreaterThan(0.1f));
        Assert.That(normal.Y, Is.EqualTo(0).Within(0.001f));
    }

    [TestCase(0, 11)]
    [TestCase(0.74f, 11)]
    [TestCase(0.76f, 0)]
    [TestCase(0.999f, 0)]
    public void Pick_FollowsTheWeights(float random, int expected)
    {
        Assert.That(ClutterPlacement.Pick(new uint[] { 11, 0, 33, 44 }, new uint[] { 12, 4, 0, 0 }, random), Is.EqualTo(expected));
    }

    [TestCase(0.1f, 1)]
    [TestCase(0.35f, 2)]
    [TestCase(0.6f, 3)]
    [TestCase(0.85f, 4)]
    public void Pick_SharesMissingWeightsEqually(float random, int expected)
    {
        Assert.That(ClutterPlacement.Pick(new uint[] { 1, 2, 3, 4 }, new uint[] { 1, 1, 1, 1 }, random), Is.EqualTo(expected));
    }

    [TestCase(3u, 1f, 0.5f, 3)]
    [TestCase(0u, 1f, 0f, 8)]
    [TestCase(3u, 0.5f, 0.6f, 2)]
    [TestCase(3u, 0f, 0.9f, 0)]
    public void Count(uint density, float multiplier, float random, int expected)
    {
        Assert.That(ClutterPlacement.GetCount(density, multiplier, random), Is.EqualTo(expected));
    }

    [Test]
    public void Random_IsRepeatableAndSpreadOut()
    {
        var first = new ClutterRandom(100, 200);
        var second = new ClutterRandom(100, 200);
        for (int i = 0; i < 100; ++i)
        {
            float value = first.Next();
            Assert.That(value, Is.EqualTo(second.Next()));
            Assert.That(value, Is.InRange(0f, 0.9999999f));
        }

        var buckets = new HashSet<int>();
        for (int x = 0; x < 100; ++x)
            buckets.Add((int)(new ClutterRandom(x, 200).Next() * 10));
        Assert.That(buckets.Count, Is.EqualTo(10));
    }
}
