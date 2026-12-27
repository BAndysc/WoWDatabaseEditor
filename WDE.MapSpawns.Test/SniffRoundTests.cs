using System;
using System.Numerics;
using NUnit.Framework;
using WDE.SniffRenderer.Rendering;

namespace WDE.MapSpawns.Test;

public class SniffRoundTests
{
    // a square of 10 yards, a side every second
    private static SniffRound Square(long start, long since = long.MinValue)
    {
        var round = new SniffRound { Start = start, Lap = 4000, Since = since };
        round.Steps.Add((0, new Vector3(0, 0, 0), 0));
        round.Steps.Add((0.25f, new Vector3(10, 0, 0), MathF.PI / 2));
        round.Steps.Add((0.5f, new Vector3(10, 10, 0), MathF.PI));
        round.Steps.Add((0.75f, new Vector3(0, 10, 0), -MathF.PI / 2));
        return round;
    }

    [Test]
    public void GoesRoundUntilItIsTold()
    {
        var obj = new SniffObject();
        obj.AddPosition(1000, default); // where the first lap ended
        Square(1000).AddLaps(obj, 14000);
        // the second lap begins at 5000, the third at 9000
        Assert.AreEqual(new Vector3(10, 0, 0), obj.Position.GetValueAt(6000));
        Assert.AreEqual(new Vector3(5, 10, 0), obj.Position.GetValueAt(7500));
        Assert.AreEqual(new Vector3(10, 10, 0), obj.Position.GetValueAt(11000));
        // nothing after the time
        Assert.AreEqual(13000, obj.Position.LastTimestamp);
        Assert.AreEqual(0, obj.MoveSpeed.GetValueAt(14000));
    }

    [Test]
    public void WhatWasBeforeItWasSeenIsNotRecorded()
    {
        var obj = new SniffObject();
        obj.AddPosition(100500, new Vector3(5, 0, 0));
        // it went round for 100 seconds before it came into sight in the middle of a side
        Square(1000, 100500).AddLaps(obj, 104000);
        Assert.AreEqual(100500, obj.Position.FirstTimestamp);
        // 99.5 seconds after the start: 24 laps and 3.5 seconds
        Assert.AreEqual(new Vector3(10, 0, 0), obj.Position.GetValueAt(102000));
        Assert.AreEqual(new Vector3(10, 10, 0), obj.Position.GetValueAt(103000));
    }

    [Test]
    public void DoesNotGoRoundForEver()
    {
        var obj = new SniffObject();
        Square(0).AddLaps(obj, long.MaxValue);
        Assert.LessOrEqual(obj.Position.LastTimestamp, 30 * 60 * 1000);
        Assert.Greater(obj.Position.Count, 1000);
    }
}
