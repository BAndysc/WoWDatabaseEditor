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

    private static bool StaysAround(params (float x, float y)[] stops)
    {
        var paths = stops.Zip(stops.Skip(1)).Select(way =>
        {
            var segment = new IWaypointProcessor.Segment(5000, 0, Place(way.First), null);
            segment.Waypoints.Add(Place(way.Second));
            var path = new IWaypointProcessor.Path { PathStartTime = DateTime.UnixEpoch };
            path.Segments.Add(segment);
            return path;
        }).ToList();
        return WanderShape.StaysAround(paths);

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
