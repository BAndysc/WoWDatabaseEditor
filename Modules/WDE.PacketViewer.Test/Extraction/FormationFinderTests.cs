using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using NSubstitute;
using NUnit.Framework;
using WDE.Common.Database;
using WDE.PacketViewer.Extraction.Formations;
using WDE.PacketViewer.Extraction.Movement;
using WDE.PacketViewer.Processing.Processors;
using WDE.QueryGenerators.Generators;
using WowPacketParser.Proto;
using Vector3 = System.Numerics.Vector3;

namespace WDE.PacketViewer.Test.Extraction;

public class FormationFinderTests
{
    private const uint Leader = 1, Left = 2, Right = 3;
    private const float Speed = 2.5f;
    private static readonly DateTime Start = new(2010, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    /// <summary>A square, 50 yards wide or as told, in its own place around the way.</summary>
    private static WalkTimeline Walk(float ahead, float left, float startSeconds = 0, float side = 50, int laps = 1)
    {
        var state = new IWaypointProcessor.UnitMovementState();
        ReadOnlySpan<(float X, float Y)> corners = [(0, 0), (side, 0), (side, side), (0, side), (0, 0)];
        var time = Start.AddSeconds(startSeconds);
        for (int i = 0; i < laps * (corners.Length - 1); ++i)
        {
            var (from, to) = (corners[i % (corners.Length - 1)], corners[i % (corners.Length - 1) + 1]);
            var (sin, cos) = MathF.SinCos(MathF.Atan2(to.Y - from.Y, to.X - from.X));
            Vec3 Place((float X, float Y) at) => new() { X = at.X + ahead * cos - left * sin, Y = at.Y + ahead * sin + left * cos };
            var ms = (uint)(side / Speed * 1000);
            var segment = new IWaypointProcessor.Segment(ms, side, Place(from), null);
            segment.Waypoints.Add(Place(to));
            var path = new IWaypointProcessor.Path { PathStartTime = time };
            path.Segments.Add(segment);
            state.Paths.Add(path);
            time = time.AddMilliseconds(ms);
        }
        return new WalkTimeline(state);
    }

    private static List<WalkingGroup> Find(params (uint Id, WalkTimeline Walk)[] units)
    {
        var pairs = new List<WalkingPair>();
        FormationFinder.FindPairs([.. units.Select(u => new FormationFinder.Unit(u.Id, u.Walk))], pairs);
        return FormationFinder.Group(pairs, _ => false);
    }

    [Test]
    public void TheOneInFrontLeads()
    {
        var group = Find((Left, Walk(-1.5f, 1.4f)), (Leader, Walk(0, 0)), (Right, Walk(-1.5f, -1.4f))).Single();
        Assert.That(group.Leader, Is.EqualTo(Leader));
        var left = group.Followers.Single(f => f.Unit == Left).Offset;
        Assert.That(left.Ahead, Is.EqualTo(-1.5f).Within(0.3f));
        Assert.That(left.Left, Is.EqualTo(1.4f).Within(0.3f));
    }

    [Test]
    public void OfTwoInARowTheRightOneLeads()
    {
        // the first follower of CMaNGOS walks on the left
        Assert.That(Find((Left, Walk(0, 2.8f)), (Leader, Walk(0, 0))).Single().Leader, Is.EqualTo(Leader));
    }

    [Test]
    public void TheSameWayAtAnotherTimeIsNoFormation() => Assert.That(Find((Leader, Walk(0, 0)), (Left, Walk(0, 0, 30))), Is.Empty);

    [Test]
    public void TwoAroundOnePlaceAreNoFormation() => Assert.That(Find((Leader, Walk(0, 0, side: 8, laps: 5)), (Left, Walk(-1.5f, 0, side: 8, laps: 5))), Is.Empty);

    [Test]
    public void OneWithAPathLeads()
    {
        var pairs = new List<WalkingPair> { new(Leader, Left, new FormationOffset(-3, 0), 1, 100) };
        Assert.That(FormationFinder.Group(pairs, unit => unit == Left).Single().Leader, Is.EqualTo(Left));
    }

    [Test]
    public void ShapesOfMangos()
    {
        var wedge = FormationLayout.Of([new Follower(Right, new FormationOffset(-1.5f, -1.4f)), new Follower(Left, new FormationOffset(-1.6f, 1.4f))]);
        Assert.That((wedge.Shape, wedge.Spread), Is.EqualTo((FormationShape.Formation3, 2)));
        Assert.That(wedge.Slots, Is.EqualTo(new[] { Left, Right }));
        Assert.That(FormationLayout.Of([new Follower(Left, new FormationOffset(-3.8f, 0))]) is { Shape: FormationShape.Formation1, Spread: 4 });
        Assert.That(FormationLayout.Of([new Follower(Left, new FormationOffset(0, 2.8f))]) is { Shape: FormationShape.Formation2, Spread: 3 });
    }

    [Test]
    public void TheWayBackIsLeftOut()
    {
        List<TrackPoint> lap = [new(new Vector3(0, 0, 0)), new(new Vector3(10, 0, 0)), new(new Vector3(20, 5, 0)), new(new Vector3(10, 0, 0))];
        var path = new PatrolPath { Shape = PatrolShape.BackAndForth, Confidence = ExtractionConfidence.High, Points = lap, Reason = "" };
        Assert.That(PatrolPathFinder.OneWay(path, new Vector3(19, 5, 0)).Select(p => p.Position.X), Is.EqualTo(new float[] { 20, 10, 0 }));
    }

    [Test]
    public async Task FormationsOfTheDatabase()
    {
        var database = Substitute.For<ICachedDatabaseProvider>();
        var row = Substitute.For<ICreatureFormation>();
        row.LeaderGuid.Returns(Leader);
        row.MemberGuid.Returns(Left);
        row.GroupAi.Returns(515u);
        database.GetCreatureFormations().Returns([row]);
        var formation = new AbstractSpawnGroupFormation { Id = 9, PathId = 9 };
        database.GetSpawnGroupFormations().Returns([formation]);
        database.GetSpawnGroupSpawnsAsync().Returns([new AbstractSpawnGroupSpawn { TemplateId = 9, Guid = 20, SlotId = 0 }, new AbstractSpawnGroupSpawn { TemplateId = 9, Guid = 21, SlotId = 1 },
            new AbstractSpawnGroupSpawn { TemplateId = 9, Guid = 22, SlotId = -1 }]);
        var known = await new SpawnFormationsLoader(database, [new TrinityFormationConventions()]).Load();

        Assert.That(known.IsFollower(Left));
        Assert.That(known.Of(20), Is.EqualTo(new FormationPlace(20, 9)));
        Assert.That(known.Of(21), Is.EqualTo(new FormationPlace(20, 9)));
        Assert.That(known.Of(22), Is.Null);
    }
}
