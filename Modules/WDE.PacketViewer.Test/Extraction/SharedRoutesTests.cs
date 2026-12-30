using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using NUnit.Framework;
using WDE.PacketViewer.Extraction;
using WDE.PacketViewer.Extraction.Movement;
using WowPacketParser.Proto;

namespace WDE.PacketViewer.Test.Extraction;

public class SharedRoutesTests
{
    private const float Side = 100, Lap = 4 * Side;

    private static Vector3 At(float way) => ((int)(way / Side) % 4, way % Side) switch
    {
        (0, var x) => new(x, 0, 0), (1, var x) => new(Side, x, 0), (2, var x) => new(Side - x, Side, 0), (_, var x) => new(0, Side - x, 0)
    };

    private static List<SniffedObject> Walker(string guid, IEnumerable<Vector3> places)
    {
        var track = new MovementTrack { MoveSeconds = 60 };
        track.Points.AddRange(places.Select(p => new TrackPoint(p)));
        track.Points[^1] = track.Points[^1] with { WaitMs = null };
        return [new SniffedObject { Guid = new UniversalGuid { Entry = 5 }, GuidString = guid, Map = 0, Tracks = { track } }];
    }

    private static List<SniffedObject> Walker(string guid, float from, float to) => Walker(guid, Enumerable.Range(0, (int)(to - from) / 5 + 1).Select(i => At(from + 5 * i)));

    [Test]
    public void AnotherOneShowsTheRestOfTheWay()
    {
        var (one, other) = (Walker("a", 50, 265), Walker("b", 250, 50 + Lap + 15));
        var alone = PatrolPathFinder.Find(one)!;
        Assert.That(alone.Shape, Is.EqualTo(PatrolShape.Partial));
        var route = new SharedRoutes([one, other]).Close(one, alone);
        Assert.That(route?.Others, Is.EqualTo(1));
        Assert.That(route!.Value.Path.Shape, Is.EqualTo(PatrolShape.Loop));
        Assert.That(route.Value.Path.Length, Is.EqualTo(Lap).Within(10));
    }

    [Test]
    public void OneWhichTurnsAroundOnTheWayClosesNothing()
    {
        // a wave runs along a line, one of it turns before the end
        var one = Walker("a", Enumerable.Range(0, 40).Select(i => new Vector3(5 * i, 0, 0)));
        var other = Walker("b", Enumerable.Range(0, 60).Select(i => new Vector3(i < 45 ? 5 * i : 5 * (90 - i), 0, 0)));
        Assert.That(new SharedRoutes([one, other]).Close(one, PatrolPathFinder.Find(one)!), Is.Null);
    }

    [Test]
    public void WhoGoesAnotherWayAfterACommonPartShowsNothing()
    {
        var one = Walker("a", 50, 265);
        // along the first one, and then straight on
        var other = Walker("b", Enumerable.Range(0, 60).Select(i => new Vector3(Side - 50 - 5 * i, Side, 0)));
        Assert.That(new SharedRoutes([one, other]).Close(one, PatrolPathFinder.Find(one)!), Is.Null);
    }
}
