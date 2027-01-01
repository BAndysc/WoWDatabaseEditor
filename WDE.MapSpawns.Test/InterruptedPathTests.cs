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

    private static Written.PacketUpdateObject Fights(bool fights = true) => Flags(fights ? GameDefines.UnitFlags.InCombat : 0);

    private static Written.PacketUpdateObject Flags(GameDefines.UnitFlags flags)
    {
        var values = new Written.UpdateValuesLegacy();
        values.Ints[UpdateFields.UnitFlags] = (long)flags;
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

    /// <summary>It gives up: players can't attack it any more, and it runs away before the client hears that the fight is over.</summary>
    [TestCase(GameDefines.UnitFlags.ImmuneToPc, false, false, 1)]
    [TestCase(GameDefines.UnitFlags.NonAttackable, false, false, 1)]
    [TestCase((GameDefines.UnitFlags)0, false, false, 0, Description = "it still fights")]
    [TestCase(GameDefines.UnitFlags.ImmuneToPc, true, false, 0, Description = "it never fought with players")]
    [TestCase(GameDefines.UnitFlags.ImmuneToPc, false, true, 0, Description = "it goes to an enemy")]
    public void WhoGivesUpRunsAway(GameDefines.UnitFlags gets, bool hadThemBefore, bool toEnemy, int ways)
    {
        var sniff = new SniffPackets().Create(0, Wolf, 0, 0, 0);
        if (hadThemBefore)
            sniff.Add(1, p => p.UpdateObject = Flags(gets));
        sniff.Add(StopsAt, p => p.UpdateObject = Flags(GameDefines.UnitFlags.InCombat | (hadThemBefore ? gets : 0)))
            .Add(StopsAt + 2000, p => p.UpdateObject = Flags(GameDefines.UnitFlags.InCombat | gets))
            .Add(StopsAt + 4000, p => p.MonsterMove = toEnemy ? GoesToEnemy(10, 40) : Move(10, 20, 40))
            .Add(StopsAt + 6000, p => p.UpdateObject = Flags(gets));
        var paths = new WaypointsProcessor();
        sniff.Feed(paths);

        Assert.That(paths.State.Values.Single().Paths, Has.Count.EqualTo(ways));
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

    /// <summary>It waits for something and goes on to the same place: one way with a pause, however long that is.</summary>
    [TestCase(StopsAt + 2000, 40, 1)]
    [TestCase(StopsAt + 20000, 40, 1, Description = "it had been there long ago without the stop")]
    [TestCase(StopsAt + 20000, 90, 2, Description = "it goes somewhere else")]
    public void AUnitWhichStoppedGoesOn(int goesOnAt, float destination, int count)
    {
        const int MsPerYard = 100;
        var sniff = new SniffPackets().Create(0, Wolf, 0, 0, 0).Add(1, p => p.MonsterMove = Move(0, 20, 40)).Add(StopsAt, p => p.MonsterMove = Move(10))
            .Add(goesOnAt, p =>
            {
                p.MonsterMove = Move(10, 20, destination);
                p.MonsterMove.MoveTime = (uint)((destination - 10) * MsPerYard);
            });
        var processor = new WaypointsProcessor();
        sniff.Feed(processor);

        var paths = processor.State.Values.Single().Paths;

        Assert.That(paths, Has.Count.EqualTo(count));
        if (count > 1)
            return;
        Assert.That(paths[0].Segments.SelectMany(s => s.Waypoints).Select(p => p.X), Is.EqualTo(new float[] { 10, 20, 40 }));
        Assert.That(paths[0].TotalMoveTime, Is.EqualTo(4000).Within(10), "without the pause");
        Assert.That(paths[0].Segments[1].Wait!.Value.TotalMilliseconds, Is.EqualTo(goesOnAt - StopsAt).Within(1));
        Assert.That((paths[0].EndTime - paths[0].PathStartTime).TotalMilliseconds, Is.EqualTo(goesOnAt - 1 + 3000).Within(1));
    }

    /// <summary>A vehicle rolls on while somebody attacks it, and stops only later.</summary>
    [Test]
    public void WhoGoesOnInAFightStopsLater()
    {
        var sniff = new SniffPackets().Create(0, Wolf, 0, 0, 0).Add(1, p => p.MonsterMove = Move(0, 20, 40)).Add(StopsAt, p => p.UpdateObject = Fights())
            .Add(StopsAt + 1000, p => p.MonsterMove = Move(20)).Add(StopsAt + 9000, p => p.UpdateObject = Fights(false)).Add(StopsAt + 10000, p => p.MonsterMove = Move(20, 40));
        var paths = new WaypointsProcessor();
        sniff.Feed(paths);

        var path = paths.State.Values.Single().Paths.Single();

        Assert.That(path.Segments.Select(s => s.MoveTime), Is.EqualTo(new uint[] { 2000, 4000 }).Within(2));
    }

    /// <summary>A spell sends one who wanders to something, and it looks at that.</summary>
    [TestCase(800, true, true)]
    [TestCase(800, false, false, Description = "it does not look at anything")]
    [TestCase(100, true, false, Description = "the hit was long before")]
    public void WhoIsSentByASpellGoesOnAPathOfItsOwn(int hitAt, bool looks, bool isOwnPath)
    {
        var bowl = SniffPackets.Creature(70, 1);
        var sniff = new SniffPackets().Create(0, Wolf, 0, 0, 0).Add(1, p => p.MonsterMove = Move(0, 40))
            .Add(hitAt, p => p.SpellGo = new Written.PacketSpellGo { Data = new Written.PacketSpellData { Caster = bowl, Spell = 5, HitTargets = { Wolf } } })
            .Add(StopsAt, p => p.MonsterMove = Move(10, 0));
        if (looks)
            sniff.Add(StopsAt + 4100, p => p.MonsterMove = new Written.PacketMonsterMove { Mover = Wolf, Position = SniffPackets.Point(0, 0, 0), LookTarget = new Written.SplineLookTarget { Target = bowl } });
        var paths = new WaypointsProcessor();
        sniff.Feed(paths);

        var found = paths.State.Values.Single().Paths;

        Assert.That(found.Select(p => (p.Segments.Count, p.IsAnswerToHit)), Is.EqualTo(isOwnPath ? new[] { (1, false), (1, true) } : [(2, false)]));
        Assert.That(found[0].Segments[0].Waypoints[^1].X, Is.EqualTo(10).Within(0.1), "it did not get to the end before");
    }
}
