using System;
using System.Linq;
using NUnit.Framework;
using WDE.PacketViewer.Processing.Processors;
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
