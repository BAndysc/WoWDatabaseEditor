extern alias parser;
using System.Linq;
using NUnit.Framework;
using WDE.Common.Database;
using WDE.PacketViewer.Processing.Processors;
using WDE.PacketViewer.Utils;
using Written = parser::WowPacketParser.Proto;

namespace WDE.MapSpawns.Test;

/// <summary>What the paths know about a unit which was stopped on its way.</summary>
public class InterruptedPathTests
{
    private const int StopsAt = 1000;

    private static readonly Written.UniversalGuid Wolf = SniffPackets.Creature(69, 1);

    private static Written.PacketMonsterMove Move(float at, params float[] points)
    {
        var move = new Written.PacketMonsterMove { Mover = Wolf, Position = SniffPackets.Point(at, 0, 0), MoveTime = 4000 };
        move.Points.AddRange(points.Select(x => SniffPackets.Point(x, 0, 0)));
        return move;
    }

    private static Written.PacketMonsterMove GoesToEnemy(float at, float enemy)
    {
        var move = Move(at, enemy);
        move.LookTarget = new Written.SplineLookTarget { Target = SniffPackets.Creature(70, 1) };
        return move;
    }

    private static Written.PacketUpdateObject Fights(bool fights = true)
    {
        var values = new Written.UpdateValuesLegacy();
        values.Ints[UpdateFields.UnitFlags] = fights ? (long)GameDefines.UnitFlags.InCombat : 0;
        var update = new Written.PacketUpdateObject();
        update.Updated.Add(new Written.UpdateObject { Guid = Wolf, Values = new Written.UpdateValues { Legacy = values } });
        return update;
    }

    [TestCase(null, true)]
    [TestCase(StopsAt + 300, false, Description = "it stops because of an enemy")]
    [TestCase(StopsAt + 5000, true)]
    public void AStoppedUnitKeepsItsPlannedPath(int? fightsAt, bool isStopKnown)
    {
        var sniff = new SniffPackets().Create(0, Wolf, 0, 0, 0).Add(1, p => p.MonsterMove = Move(0, 20, 40)).Add(StopsAt, p => p.MonsterMove = Move(10));
        if (fightsAt is { } time)
            sniff.Add(time, p => p.UpdateObject = Fights());
        var paths = new WaypointsProcessor();
        sniff.Feed(paths);

        var segment = paths.State.Values.Single().Paths.Single().Segments.Single();

        Assert.That(segment.Waypoints.Select(p => p.X), Is.EqualTo(new float[] { 20, 40 }));
        Assert.That(segment.Stop?.Position.X, Is.EqualTo(isStopKnown ? 10f : null));
    }

    // an escort: it goes to who attacks it, comes back and goes on. The client hears of the fight before or after the first step
    [Test]
    public void AFightIsNoPartOfTheWay([Values] bool isToldFirst, [Values] bool returnsInFight, [Values(3000, 60000)] int fightMs)
    {
        var sniff = new SniffPackets().Create(0, Wolf, 0, 0, 0).Add(1, p => p.MonsterMove = Move(0, 20, 40));
        if (isToldFirst)
            sniff.Add(StopsAt, p => p.UpdateObject = Fights());
        sniff.Add(StopsAt, p => p.MonsterMove = GoesToEnemy(10, -30));
        if (!isToldFirst)
            sniff.Add(StopsAt, p => p.UpdateObject = Fights());
        int over = StopsAt + fightMs;
        sniff.Add(over, p => p.MonsterMove = GoesToEnemy(-20, -25));
        if (returnsInFight)
            sniff.Add(over + 100, p => p.MonsterMove = Move(-20, 10));
        sniff.Add(over + 200, p => p.UpdateObject = Fights(false));
        if (!returnsInFight)
            sniff.Add(over + 300, p => p.MonsterMove = Move(-20, 10));
        sniff.Add(over + 3000, p => p.MonsterMove = Move(10, 20, 40));
        var paths = new WaypointsProcessor();
        sniff.Feed(paths);

        var path = paths.State.Values.Single().Paths.Single();

        Assert.That(path.Segments.SelectMany(s => s.Waypoints).Select(p => p.X), Is.EqualTo(new float[] { 10, 20, 40 }));
        Assert.That(path.TotalMoveTime, Is.EqualTo(5000).Within(10));
    }

    [Test]
    public void WhatAUnitDoesLongAfterAFightIsAnotherWay()
    {
        var sniff = new SniffPackets().Create(0, Wolf, 0, 0, 0).Add(1, p => p.MonsterMove = Move(0, 20, 40))
            .Add(StopsAt, p => p.MonsterMove = GoesToEnemy(10, -30)).Add(StopsAt, p => p.UpdateObject = Fights())
            .Add(StopsAt + 2000, p => p.UpdateObject = Fights(false)).Add(StopsAt + 60000, p => p.MonsterMove = Move(10, 50));
        var paths = new WaypointsProcessor();
        sniff.Feed(paths);

        Assert.That(paths.State.Values.Single().Paths, Has.Count.EqualTo(2));
    }
}
