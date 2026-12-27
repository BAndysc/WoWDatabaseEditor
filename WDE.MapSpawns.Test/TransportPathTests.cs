using System;
using System.Numerics;
using NUnit.Framework;
using WDE.MapRenderer.Managers.Transports;
using WDE.MpqReader.DBC;

namespace WDE.MapSpawns.Test;

public class TransportPathTests
{
    private static TaxiPathNode Node(int index, int map, float x, float y, int flags = 0, int delay = 0)
        => new(1, index, map, x, y, 0, flags, delay);

    // a straight way of 1000 yards between two stops; the first and the last place only give the direction
    private static TransportPath Straight(float speed = 10, float acceleration = 1)
    {
        return new TransportPath(new[]
        {
            Node(0, 0, -100, 0),
            Node(1, 0, 0, 0, TaxiPathNode.FlagStop, 30),
            Node(2, 0, 500, 0),
            Node(3, 0, 1000, 0, TaxiPathNode.FlagStop, 60),
            Node(4, 0, 1100, 0, TaxiPathNode.FlagTeleport)
        }, speed, acceleration);
    }

    [Test]
    public void ARoundIsTheWaitsAndTheWay()
    {
        // 1000 yards at 10 yards a second, with 10 seconds lost to speeding up and slowing down
        Assert.AreEqual((30 + 60 + 1000 / 10f + 10) * 1000, Straight().Period, 50);
    }

    [Test]
    public void WaitsWhereItStops()
    {
        var path = Straight();
        Assert.IsTrue(path.TryGetPlace(15000, 0, out var map, out var position, out var orientation));
        Assert.AreEqual(0, map);
        Assert.AreEqual(0, position.X, 0.01f);
        Assert.AreEqual(0, orientation, 0.01f);
    }

    [Test]
    public void SpeedsUpKeepsItsSpeedAndSlowsDown()
    {
        var path = Straight();
        // 4 seconds after it left: half of 1 yard a second more every second
        path.TryGetPlace(34000, 0, out _, out var position, out _);
        Assert.AreEqual(8, position.X, 0.5f);
        // 50 yards to get to the speed in 10 seconds, then 10 yards a second
        path.TryGetPlace(30000 + 10000 + 20000, 0, out _, out position, out _);
        Assert.AreEqual(250, position.X, 1f);
        // 4 seconds before it stops
        path.TryGetPlace(30000 + 110000 - 4000, 0, out _, out position, out _);
        Assert.AreEqual(992, position.X, 0.5f);
        // it waits at the other end
        path.TryGetPlace(30000 + 110000 + 30000, 0, out _, out position, out _);
        Assert.AreEqual(1000, position.X, 0.01f);
    }

    [Test]
    public void AShortWayNeverGetsToTheSpeed()
    {
        var path = new TransportPath(new[]
        {
            Node(0, 0, -10, 0),
            Node(1, 0, 0, 0, TaxiPathNode.FlagStop, 1),
            Node(2, 0, 16, 0, TaxiPathNode.FlagStop, 1),
            Node(3, 0, 26, 0)
        }, 30, 1);
        // 8 yards faster and faster, 8 slower and slower: 4 seconds each
        Assert.AreEqual(2000 + 8000, path.Period, 20);
        path.TryGetPlace(1000 + 4000, 0, out _, out var position, out _);
        Assert.AreEqual(8, position.X, 0.2f);
    }

    [Test]
    public void GoesRoundAndRound()
    {
        var path = Straight();
        path.TryGetPlace(34000, 0, out _, out var first, out _);
        path.TryGetPlace(34000 + 3 * (double)path.Period, 0, out _, out var later, out _);
        Assert.AreEqual(first.X, later.X, 0.5f);
    }

    [Test]
    public void TheRoundOfTheServerStretchesTheTime()
    {
        var path = Straight();
        float period = path.Period * 1.01f;
        path.TryGetPlace(30000 * 1.01, period, out _, out var position, out _);
        Assert.AreEqual(0, position.X, 0.1f);
        path.TryGetPlace((30000 + 110000 + 1000) * 1.01, period, out _, out position, out _);
        Assert.AreEqual(1000, position.X, 0.1f);
    }

    [Test]
    public void CrossesToAnotherMap()
    {
        var path = new TransportPath(new[]
        {
            Node(0, 0, -100, 0),
            Node(1, 0, 0, 0, TaxiPathNode.FlagStop, 10),
            Node(2, 0, 500, 0),
            Node(3, 0, 600, 0),
            Node(4, 571, 5000, 100),
            Node(5, 571, 5000, 200),
            Node(6, 571, 5000, 700, TaxiPathNode.FlagStop, 10),
            Node(7, 571, 5000, 800)
        }, 10, 1);
        // 500 yards on each map, as one way from a stop to the other
        Assert.AreEqual((10 + 10 + 1000 / 10f + 10) * 1000, path.Period, 50);
        path.TryGetPlace(10000 + 30000, 0, out var map, out var position, out _);
        Assert.AreEqual(0, map);
        Assert.AreEqual(250, position.X, 1f);
        path.TryGetPlace(10000 + 80000, 0, out map, out position, out var orientation);
        Assert.AreEqual(571, map);
        Assert.AreEqual(5000, position.X, 0.01f);
        Assert.AreEqual(200 + 250, position.Y, 1f);
        Assert.AreEqual(MathF.PI / 2, orientation, 0.01f);
    }

    [Test]
    public void WithoutAStopItKeepsItsSpeed()
    {
        var path = new TransportPath(new[]
        {
            Node(0, 0, -100, 0),
            Node(1, 0, 0, 0),
            Node(2, 0, 500, 0),
            Node(3, 0, 1000, 0),
            Node(4, 0, 1100, 0)
        }, 10, 1);
        Assert.AreEqual(100000, path.Period, 50);
        path.TryGetPlace(25000, 0, out _, out var position, out _);
        Assert.AreEqual(250, position.X, 1f);
    }

    [Test]
    public void LeavesAPieceAtItsSpeed()
    {
        // 500 yards after the stop, to the end of the piece: 5 seconds are lost to speeding up, none to slowing down
        var path = new TransportPath(new[]
        {
            Node(0, 0, -100, 0, TaxiPathNode.FlagStop, 10),
            Node(1, 0, 0, 0, TaxiPathNode.FlagStop, 20),
            Node(2, 0, 500, 0),
            Node(3, 0, 600, 0)
        }, 10, 1);
        // the stop at the place which only gives the direction is none
        Assert.AreEqual((20 + 500 / 10f + 5) * 1000, path.Period, 50);
        path.TryGetPlace(20000 + 54000, 0, out _, out var position, out _);
        Assert.AreEqual(490, position.X, 1f);
    }

    [Test]
    public void ComesToAPieceAtItsSpeed()
    {
        var path = new TransportPath(new[]
        {
            Node(0, 0, -100, 0),
            Node(1, 0, 0, 0),
            Node(2, 0, 500, 0, TaxiPathNode.FlagStop, 20),
            Node(3, 0, 600, 0)
        }, 10, 1);
        Assert.AreEqual((20 + 500 / 10f + 5) * 1000, path.Period, 50);
        path.TryGetPlace(1000, 0, out _, out var position, out _);
        Assert.AreEqual(10, position.X, 1f);
        // it waits at the end, then it is at the beginning again
        path.TryGetPlace(55000 + 10000, 0, out _, out position, out _);
        Assert.AreEqual(500, position.X, 0.01f);
    }

    [Test]
    public void FindsItsTimeFromAPlace()
    {
        var path = Straight();
        double time = path.FindTimeNear(0, new Vector3(250, 3, 0), 0);
        Assert.AreEqual(60000, time, 300);
        Assert.AreEqual(-1, path.FindTimeNear(1, new Vector3(250, 3, 0), 0));
    }

    [Test]
    public void NoPlacesNoPath()
    {
        Assert.IsFalse(new TransportPath(default, 10, 1).IsValid);
        Assert.IsFalse(new TransportPath(default, 10, 1).TryGetPlace(0, 0, out _, out _, out _));
    }
}
