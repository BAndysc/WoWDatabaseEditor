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

    private static Written.PacketUpdateObject Fights()
    {
        var values = new Written.UpdateValuesLegacy();
        values.Ints[UpdateFields.UnitFlags] = (long)GameDefines.UnitFlags.InCombat;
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
}
