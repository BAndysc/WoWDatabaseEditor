using System;
using System.Linq;
using NUnit.Framework;
using WDE.PacketViewer.Mcp.SniffEvents;
using WDE.PacketViewer.Processing.Processors;
using WDE.PacketViewer.Utils;
using WowPacketParser.Proto;

namespace WDE.PacketViewer.Test.Extraction;

public class WanderShapeTests
{
    // 6 moves through an area of 20 x 20 yards
    private static readonly (float x, float y)[] Around = [(0, 0), (15, 12), (3, 18), (17, 2), (5, 9), (19, 19), (1, 4)];

    private static bool StaysAround(params (float x, float y)[] stops) => WanderShape.StaysAround(PathsOf(stops));

    // it can turn at once, without a pause: then everything is one path
    private static bool NeverReturns(params (float x, float y)[] stops)
    {
        var whole = new IWaypointProcessor.Path();
        whole.Segments.AddRange(PathsOf(stops).SelectMany(p => p.Segments));
        return WanderShape.NeverReturns([whole]);
    }

    private static readonly (float x, float y)[] Elsewhere = [.. Around, (12, 7), (8, 16), (18, 8)];

    [Test]
    public void WhoGoesToANewPlaceEachTimeWanders() => Assert.IsTrue(NeverReturns(Elsewhere));

    [Test]
    public void WhoComesToTheSamePlacesFollowsAPath() => Assert.IsFalse(NeverReturns([.. Around, .. Around]));

    [Test]
    public void ALongWayWithNewPlacesIsAPath() => Assert.IsFalse(NeverReturns([.. Enumerable.Range(0, 12).Select(i => (i * 10f, i % 2 * 5f))]));

    [TestCase(0f, 0f, true)]
    [TestCase(0f, 1f, false, Description = "another direction each time: only one place is left, which can be the home after a fight")]
    [TestCase(null, null, false, Description = "it never turns at the end")]
    public void WhoLooksTheSameWayAtTheSamePlacesWorksThere(float? first, float? again, bool isRound)
    {
        var paths = PathsOf([(0, 0), (5, 5), (9, 1), (3, 8), (5, 5), (9, 1)]);
        paths[0].Segments[0].FinalOrientation = first;
        paths[3].Segments[0].FinalOrientation = again;
        paths[1].Segments[0].FinalOrientation = paths[4].Segments[0].FinalOrientation = first == null ? null : 2;
        foreach (var path in paths)
            path.IsFirstPathAfterCombat = true;
        Assert.That(WanderShape.TurnsAtPlaces(paths), Is.EqualTo(isRound));
    }

    /// <summary>E.g. it goes to somebody for a talk, who is each time somewhere else.</summary>
    [TestCase(false, true)]
    [TestCase(true, false, Description = "after a fight everybody goes home")]
    public void WhoComesHomeWithoutAFightWasSentAway(bool fought, bool isSent)
    {
        var paths = PathsOf([(0, 0), (5, 5), (0, 0), (9, 1), (0, 0)]);
        foreach (var home in new[] { paths[1], paths[3] })
            (home.Segments[0].FinalOrientation, home.IsFirstPathAfterCombat) = (3, fought);
        Assert.That(WanderShape.TurnsAtPlaces(paths), Is.EqualTo(isSent));

        // (its first moves looked random, only the whole sniff tells)
        var (sniff, guid) = (SceneDoubtsTests.NewSniff(), new UniversalGuid { Entry = 7, KindCase = UniversalGuid.KindOneofCase.Guid64, Guid64 = new UniversalGuid64 { Low = 1 } });
        sniff.Waypoints.State[guid] = new IWaypointProcessor.UnitMovementState();
        sniff.Waypoints.State[guid].Paths.AddRange(paths);
        sniff.Objects[guid] = new SniffObjectInfo { Guid = guid.ToHexString(), Entry = 7, ObjectType = UniversalHighGuid.Creature, EventCounts = { [SniffEventType.MoveRandom] = 1 } };
        sniff.Events.Add(new SniffEvent { Type = SniffEventType.MoveRandom, Guid = guid.ToHexString(), Entry = 7, ObjectType = UniversalHighGuid.Creature, Position = [5, 5, 0] });
        sniff.FinishMoves();
        Assert.That(sniff.Events[0].Type, Is.EqualTo(isSent ? SniffEventType.Move : SniffEventType.MoveRandom));
    }

    private static IWaypointProcessor.Path[] PathsOf((float x, float y)[] stops)
    {
        return [.. stops.Zip(stops.Skip(1)).Select(way =>
        {
            var segment = new IWaypointProcessor.Segment(5000, 0, Place(way.First), null);
            segment.Waypoints.Add(Place(way.Second));
            segment.Destination = Place(way.Second);
            var path = new IWaypointProcessor.Path { PathStartTime = DateTime.UnixEpoch };
            path.Segments.Add(segment);
            return path;
        })];

        static Vec3 Place((float x, float y) at) => new() { X = at.x, Y = at.y };
    }

    [Test]
    public void WhoWalksManyYardsInASmallAreaWanders() => Assert.IsTrue(StaysAround(Around));

    [Test]
    public void FewMovesTellNothing() => Assert.IsFalse(StaysAround(Around[..4]));

    [Test]
    public void WhoGetsFurtherFollowsAPath() => Assert.IsFalse(StaysAround((0, 0), (10, 5), (20, 0), (30, 5), (40, 0), (50, 5)));

    [Test]
    public void NobodyWandersThatFar() => Assert.IsFalse(StaysAround([.. Around.Select(p => (p.x * 5, p.y * 5))]));

    [Test]
    public void WithoutMovesNobodyWanders() => Assert.IsFalse(StaysAround());
}
