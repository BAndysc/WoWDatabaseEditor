using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using NUnit.Framework;
using WDE.PacketViewer.Extraction.Movement;
using WDE.PacketViewer.Processing.Processors;
using WowPacketParser.Proto;

namespace WDE.PacketViewer.Test.Extraction;

public class PatrolPathFinderTests
{
    private static readonly Vector3[] Square = { new(0, 0, 0), new(40, 0, 0), new(40, 40, 0), new(0, 40, 0) };
    private static readonly Vector3[] Line = { new(0, 0, 0), new(30, 0, 0), new(60, 20, 0) };

    private static MovementTrack Track(IEnumerable<TrackPoint> points)
    {
        var track = new MovementTrack();
        track.Points.AddRange(points);
        track.Points[^1] = track.Points[^1] with { WaitMs = null };
        track.MoveSeconds = track.Length / 2.5f;
        return track;
    }

    private static IEnumerable<TrackPoint> Walk(Vector3[] corners, int steps, int from = 0) =>
        Enumerable.Range(from, steps).Select(i => new TrackPoint(corners[i % corners.Length]));

    private static IEnumerable<TrackPoint> Bounce(int turns)
    {
        for (int i = 0; i < turns; ++i)
            for (int j = 0; j < Line.Length - 1; ++j)
                yield return new TrackPoint(i % 2 == 0 ? Line[j] : Line[Line.Length - 1 - j], i > 0 && j == 0 ? 5000u : 0);
        yield return new TrackPoint(turns % 2 == 0 ? Line[0] : Line[^1]);
    }

    private static void AssertCorners(PatrolPath path, Vector3[] corners)
    {
        foreach (var corner in corners)
            Assert.That(path.Points.Min(p => Vector3.Distance(p.Position, corner)), Is.LessThan(2), $"corner {corner} is missing");
    }

    [Test]
    public void FindsLoopWalkedTwice()
    {
        var path = PatrolPathFinder.Find(new[] { Track(Walk(Square, 10)) });
        Assert.That(path, Is.Not.Null);
        Assert.That(path!.Shape, Is.EqualTo(PatrolShape.Loop));
        Assert.That(path.Confidence, Is.EqualTo(ExtractionConfidence.High));
        Assert.That(path.Length, Is.EqualTo(160).Within(5));
        Assert.That(path.Points.Count, Is.LessThanOrEqualTo(6));
        Assert.That(path.Speed, Is.EqualTo(2.5f).Within(0.1f));
        AssertCorners(path, Square);
    }

    [TestCase(5, true)]
    [TestCase(7, false, Description = "it began the second lap")]
    [TestCase(10, false)]
    public void KnowsIfItWasWalkedOnce(int points, bool once) =>
        Assert.That(PatrolPathFinder.Find([Track(Walk(Square, points))])!.WasWalkedOnce, Is.EqualTo(once));

    [Test]
    public void TheStopWhereTheLoopBeginsIsNotWrittenTwice()
    {
        var walk = Walk(Square, 14).Select((p, i) => i % 4 == 0 ? p with { WaitMs = 6000 } : p);
        var path = PatrolPathFinder.Find([Track(walk)])!;
        Assert.That(path.Shape, Is.EqualTo(PatrolShape.Loop));
        Assert.That(path.Points.Count(p => p.WaitMs is > 0), Is.EqualTo(1), string.Join("; ", path.Points));
    }

    /// <summary>Fenrick 27842 stands 14.6, 19.4 and 21.8 s at one stop.</summary>
    [TestCase(14_600u, 21_800u, true)]
    [TestCase(19_000u, 19_900u, false)]
    public void TellsWhenTheStopsAreNotEquallyLong(uint shortest, uint longest, bool isUneven)
    {
        uint[] waits = [longest, shortest, 19_400];
        var walk = Walk(Square, 14).Select((p, i) => i % 4 == 1 && i / 4 < waits.Length ? p with { WaitMs = waits[i / 4] } : p);
        var stop = PatrolPathFinder.Find([Track(walk)])!.Points.Single(p => p.WaitMs is > 0);
        Assert.That(stop.WaitMs, Is.EqualTo(19_400));
        Assert.That(stop.Spread, Is.EqualTo(isUneven ? new StaySpread(shortest, longest) : (StaySpread?)null));
    }

    [Test]
    public void ALoopWhichComesTwiceToOnePlaceCanStopThereOnce()
    {
        // from the second corner to a place aside and back
        Vector3[] corners = [Square[0], Square[1], new(60, -20, 0), Square[1], Square[2], Square[3]];
        var walk = Walk(corners, 20).Select((p, i) => i % corners.Length == 3 ? p with { WaitMs = 18000 } : p);
        var path = PatrolPathFinder.Find([Track(walk)])!;
        Assert.That(path.Shape, Is.EqualTo(PatrolShape.Loop));
        var stops = path.Points.Where(p => p.WaitMs is > 0).ToList();
        Assert.That(stops, Has.Count.EqualTo(1), string.Join("; ", path.Points));
        Assert.That(stops[0].WaitMs, Is.EqualTo(18000));
    }

    [Test]
    public void FindsBackAndForthWithStops()
    {
        var path = PatrolPathFinder.Find(new[] { Track(Bounce(5)) });
        Assert.That(path!.Shape, Is.EqualTo(PatrolShape.BackAndForth));
        AssertCorners(path, Line);
        var ends = path.Points.Where(p => p.WaitMs is > 0).ToList();
        Assert.That(ends.Count, Is.EqualTo(2), string.Join("; ", path.Points));
        Assert.That(ends.All(p => p.WaitMs == 5000));
    }

    [Test]
    public void TheEndsAreExactlyWhereTheUnitTurned()
    {
        // (the server adds points right before the ends)
        Vector3[] there = [new(0.4f, 0, 0), new(2.3f, 0.1f, 0.2f), new(10.1f, 0.4f, 0.2f), new(12.3f, 0.5f, 0)];
        var walk = Enumerable.Range(0, 6).SelectMany(lap => (lap % 2 == 0 ? there : there.Reverse()).Skip(lap == 0 ? 0 : 1)
            .Select((p, i) => new TrackPoint(p, i == there.Length - (lap == 0 ? 1 : 2) ? 19000u : 0)));
        var path = PatrolPathFinder.Find([Track(walk)])!;
        Assert.That(path.Shape, Is.EqualTo(PatrolShape.BackAndForth));
        Assert.That(path.Points.Select(p => p.Position).OrderBy(p => p.X), Is.EqualTo(new[] { there[0], there[^1] }));
    }

    [Test]
    public void AStopOnlyOnTheWayBackStaysThere()
    {
        // no point of the way there is at the stop
        TrackPoint[] there = [new(new(0, 0, 0), 9000), new(new(5, 0, 0)), new(new(25, 0, 0))];
        TrackPoint[] back = [new(new(30, 0, 0), 7000), new(new(15, 0, 0), 4000), new(new(5, 0, 0))];
        var path = PatrolPathFinder.Find([Track(Enumerable.Range(0, 3).SelectMany(_ => there.Concat(back)).Append(there[0]))])!;
        Assert.That(path.Shape, Is.EqualTo(PatrolShape.BackAndForth));
        Assert.That(path.StopsAreSameBothWays, Is.False);
        var points = PatrolPathFinder.StartAt(path, there[0].Position);
        Assert.That(points.Select(p => (p.Position.X, p.WaitMs ?? 0)), Is.EquivalentTo(new[] { (0f, 9000u), (15f, 0u), (30f, 7000u), (15f, 4000u) }));
    }

    [TestCase(2f, 2.05f, true)]
    [TestCase(2f, 0.5f, false, Description = "another side every time")]
    public void AStopHasAFacingWhenItIsAlwaysTheSame(float first, float second, bool hasFacing)
    {
        TrackPoint Far(float facing) => new(new(30, 0, 0), 7000, facing);
        TrackPoint near = new(new(0, 0, 0), 9000);
        var path = PatrolPathFinder.Find([Track([near, Far(first), near, Far(second), near, Far(first), near])])!;
        Assert.That(path.Points.Single(p => p.Position.X > 20).Orientation, hasFacing ? Is.EqualTo(first) : Is.Null);
    }

    [TestCase(4, 70, true, Description = "criss-cross in a few yards")]
    [TestCase(4, 16, false, Description = "once around the square")]
    [TestCase(40, 700, false, Description = "the way through a large room")]
    public void ManyWindingsInAFewYardsAreNoPath(float side, float length, bool isShuffling)
    {
        var path = new PatrolPath
        {
            Shape = PatrolShape.Loop, Confidence = ExtractionConfidence.High, Speed = 2.5f, Length = length, Reason = "",
            Points = [new(new Vector3(0, 0, 0)), new(new Vector3(side, 0, 0)), new(new Vector3(side, side, 0)), new(new Vector3(0, side, 0))]
        };
        Assert.That(PatrolPathFinder.IsShuffling(path), Is.EqualTo(isShuffling));
    }

    [Test]
    public void JoinsPartsSeenAtDifferentTimes()
    {
        var path = PatrolPathFinder.Find(new[] { Track(Walk(Square, 4)), Track(Walk(Square, 4, 2)), Track(Walk(Square, 3, 1)) });
        Assert.That(path!.Shape, Is.EqualTo(PatrolShape.Loop));
        AssertCorners(path, Square);
    }

    [TestCase(15, 2, true)]
    [TestCase(15, 3, true, Description = "in three parts")]
    [TestCase(5, 2, false, Description = "too short to know that it is the same way")]
    public void ALoopSeenInPartsIsClosed(float overlap, int parts, bool isClosed)
    {
        // around a square of 100 yd, each part goes on a bit into the next one
        const float side = 100, lap = 4 * side;
        Vector3 At(float way) => ((int)(way / side) % 4, way % side) switch
        {
            (0, var x) => new(x, 0, 0), (1, var x) => new(side, x, 0), (2, var x) => new(side - x, side, 0), (_, var x) => new(0, side - x, 0)
        };
        var tracks = Enumerable.Range(0, parts).Select(part =>
        {
            var from = 50 + part * lap / parts;
            return Track(Enumerable.Range(0, (int)(lap / parts + overlap) + 1).Select(i => new TrackPoint(At(from + i))));
        }).ToArray();
        var path = PatrolPathFinder.Find(tracks)!;
        Assert.That(path.Shape, Is.EqualTo(isClosed ? PatrolShape.Loop : PatrolShape.Partial), path.Reason);
        if (isClosed)
            Assert.That(path.Length, Is.EqualTo(lap).Within(6), string.Join("; ", path.Points));
    }

    [Test]
    public void SeveralLapsAreNotOne()
    {
        // two laps, the second one a bit too far beside the first one, and a third one which begins on the first one again
        static IEnumerable<TrackPoint> Lap(float beside) => Square.Select(p => new TrackPoint(p * (1 + beside / 20)));
        var path = PatrolPathFinder.Find(new[] { Track([.. Lap(0), .. Lap(2), new TrackPoint(Square[0]), new TrackPoint(new Vector3(15, 0, 0))]) })!;
        Assert.That(path.Shape == PatrolShape.Loop && path.Length > 250, Is.False, $"{path.Reason}, {path.Length}");
    }

    /// <summary>A smith goes between two places of work.</summary>
    [TestCase(1f, true)]
    [TestCase(null, false, Description = "it does not turn to anything there")]
    public void AShortRoundIsToldByItsStops(float? facing, bool isRound)
    {
        TrackPoint[] stops = [new(new Vector3(0, 0, 0), 9000, facing), new(new Vector3(4, 0, 0), 12_000, facing + 2)];
        var path = PatrolPathFinder.Find([Track([stops[0] with { Orientation = null }, stops[1], .. stops])]);
        Assert.That(path is { Shape: PatrolShape.Loop, Points.Count: 2 }, Is.EqualTo(isRound));
    }

    /// <summary>A cook goes from his place to three pots, and looks at nobody there.</summary>
    [TestCase(false, true)]
    [TestCase(true, false, Description = "once it went to another pot")]
    public void AShortRoundIsToldByItsWays(bool goesElsewhere, bool isRound)
    {
        TrackPoint home = new(new Vector3(0, 0, 0), 60_000, 1f), first = new(new Vector3(4, 0, 0), 11_000), second = new(new Vector3(4, 1, 0), 12_000), third = new(new Vector3(0, 3.5f, 0), 17_000);
        var start = home with { Orientation = null };
        var path = PatrolPathFinder.Find([Track([start, first, second, third, home]), Track([start, first]), Track([third, home]), Track([goesElsewhere ? first : second, third])])!;
        Assert.That(path is { Shape: PatrolShape.Loop, Points.Count: 4 }, Is.EqualTo(isRound));
        if (isRound)
            Assert.That(path.Points, Is.EqualTo(new[] { home, first, second, third }));
    }

    [TestCase(false)]
    [TestCase(true)]
    public void TheWayToThePathIsNoPartOfIt(bool isReversed)
    {
        // from a place 5 yd beside the path to its end, to the other end, and a part of the way back
        Vector3[] walk = [new(20, 5, 0), new(0, 0, 0), new(30, 0, 0), new(60, 20, 0), new(35, 3.33f, 0)];
        if (isReversed)
            System.Array.Reverse(walk);
        var path = PatrolPathFinder.Find(new[] { Track(walk.Select(p => new TrackPoint(p))) })!;
        Assert.That(path.Shape, Is.EqualTo(PatrolShape.BackAndForth));
        Assert.That(path.Length, Is.EqualTo(2 * (30 + 36)).Within(6), string.Join("; ", path.Points));
        AssertCorners(path, Line);
    }

    [TestCase(20, 60, true)]
    [TestCase(45, 50, false, Description = "too short to know that it is the same way")]
    public void TheEndsCanBeSeenAtDifferentTimes(float from, float to, bool isJoined)
    {
        // it turns at 0 while it is seen the first time, and at 100 the second time: both times it goes to its end first
        Vector3 At(float x) => new(x, 0, 0);
        TrackPoint[] first = [new(At(to)), new(At(0), 5000), new(At(10))], second = [new(At(from)), new(At(100), 7000), new(At(90))];
        var path = PatrolPathFinder.Find([Track(first), Track(second)])!;
        Assert.That(path.Shape, Is.EqualTo(PatrolShape.BackAndForth));
        Assert.That(path.Points.Max(p => p.Position.X) - path.Points.Min(p => p.Position.X), Is.EqualTo(isJoined ? 100 : 100 - Math.Min(from, 100 - to)).Within(0.5f), string.Join("; ", path.Points));
        Assert.That(path.Reason.Contains("different times"), Is.EqualTo(isJoined));
    }

    [TestCase(PatrolShape.Partial, 9.9f, 60, true)]
    [TestCase(PatrolShape.Partial, 2.5f, 60, false, Description = "it walks")]
    [TestCase(PatrolShape.Partial, 9.9f, 30, false, Description = "its home is on the way")]
    [TestCase(PatrolShape.Loop, 9.9f, 60, false)]
    public void WhoRunsHomeIsOnNoPath(PatrolShape shape, float speed, float home, bool expected)
    {
        var path = new PatrolPath { Shape = shape, Confidence = ExtractionConfidence.Low, Speed = speed, Reason = "", Points = [new(new Vector3(0, 0, 0)), new(new Vector3(60, 0, 0))] };
        Assert.That(path.IsRunTo(new Vector3(home, 0, 0)), Is.EqualTo(expected));
    }

    [TestCase(new float[] { 0, 0, 30, 2, 8, 6, 34, 9 }, true)]
    [TestCase(new float[] { 0, 0, 30, 0, 30, 30, 0, 30 }, false, Description = "three sides of a square")]
    [TestCase(new float[] { 0, 0, 30, 2, 8, 6 }, false, Description = "it turned once")]
    public void AWayWhichTurnsRoundAgainAndAgainIsNoPath(float[] xy, bool isZigzag)
    {
        var path = new PatrolPath { Shape = PatrolShape.Partial, Reason = "", Confidence = ExtractionConfidence.Low,
            Points = [.. xy.Chunk(2).Select(p => new TrackPoint(new Vector3(p[0], p[1], 0)))] };
        Assert.That(PatrolPathFinder.IsZigzag(path), Is.EqualTo(isZigzag));
    }

    [Test]
    public void StraightWalkIsPartial()
    {
        var path = PatrolPathFinder.Find(new[] { Track(Line.Select(p => new TrackPoint(p))) });
        Assert.That(path!.Shape, Is.EqualTo(PatrolShape.Partial));
        Assert.That(path.Confidence, Is.Not.EqualTo(ExtractionConfidence.High));
    }

    [Test]
    public void TheLastStopIsAtTheEndOfTheWay()
    {
        var path = PatrolPathFinder.Find([Track([new(new Vector3(14, 4, 0)), new(new Vector3(0.8f, 0.5f, 0)), new(Vector3.Zero, null, 1.25f) { AtLeastMs = 9000 }])])!;
        Assert.That(path.Points[^1].Position, Is.EqualTo(Vector3.Zero));
        Assert.That(path.Points.ConvertAll(p => p.WaitMs is > 0), Is.EqualTo(path.Points.ConvertAll(p => p.Position == Vector3.Zero)));
    }

    [Test]
    public void CyclicSplineIsTheWholeLap()
    {
        var track = new MovementTrack { IsCyclic = true };
        track.Points.AddRange(Square.Select(p => new TrackPoint(p)));
        var path = PatrolPathFinder.Find(new[] { track });
        Assert.That(path!.Shape, Is.EqualTo(PatrolShape.Loop));
        Assert.That(path.Points.Count, Is.EqualTo(4));
    }

    /// <summary>The server repeats the first three points for the curve.</summary>
    [Test]
    public void AClosedSplineKeepsPointsWhichAreClose()
    {
        Vector3[] points =
        [
            new(1247.8f, 1814.6f, 110), new(1251.6f, 1811.5f, 110), new(1253.1f, 1812, 110), new(1255.7f, 1814.4f, 110),
            new(1255.6f, 1817.3f, 110), new(1253.6f, 1818.7f, 110), new(1249.6f, 1819, 110), new(1248.3f, 1817.2f, 110)
        ];
        var whole = new IWaypointProcessor.Segment(2987, 0, new Vec3(), null) { Flags = UniversalSplineFlag.Cyclic };
        whole.Waypoints.AddRange(points.Concat(points.Take(3)).Select(p => new Vec3 { X = p.X, Y = p.Y, Z = p.Z }));
        var state = new IWaypointProcessor.UnitMovementState();
        state.Paths.Add(new IWaypointProcessor.Path { Segments = { whole } });
        Assert.That(PatrolPathFinder.Find(PatrolPathFinder.Split(state))!.Points.Select(p => p.Position), Is.EquivalentTo(points));
    }

    [TestCase(20, 20, true)]
    [TestCase(20, 25, false, Description = "an ellipse")]
    public void ACircleOfTheServerIsKnown(float width, float height, bool isCircle)
    {
        const int points = 16;
        var track = new MovementTrack { IsCyclic = true };
        for (int i = 0; i < points; ++i)
        {
            var (y, x) = MathF.SinCos(MathF.Tau * i / points);
            track.Points.Add(new TrackPoint(new Vector3(100 + x * width, y * height, 5)));
        }
        Assert.That(PatrolPathFinder.Find([track])!.CircleRadius(), isCircle ? Is.EqualTo(width).Within(0.01f) : Is.Null);
    }

    [Test]
    public void AClosedSplineGoesInCurves()
    {
        var track = new MovementTrack { IsCyclic = true };
        track.Points.AddRange(new[] { new Vector3(100, 0, 0), new Vector3(0, 100, 0), new Vector3(-100, 0, 0), new Vector3(0, -100, 0) }.Select(p => new TrackPoint(p)));
        var path = PatrolPathFinder.Find([track])!;
        // the middle of the curve between two points is outside of the straight line, which passes 50 50
        Assert.That(path.DistanceTo(new Vector3(62.5f, 62.5f, 0)), Is.LessThan(0.1f));
        Assert.That(path.DistanceTo(new Vector3(50, 50, 0)), Is.GreaterThan(10));
    }

    [Test]
    public void TheWayToACyclicSplineIsNoPartOfTheLap()
    {
        var whole = new IWaypointProcessor.Segment(20000, 0, new Vec3(), null) { Flags = UniversalSplineFlag.Cyclic };
        whole.Waypoints.AddRange(Square.Prepend(new Vector3(500, 0, 0)).Append(Square[0]).Select(p => new Vec3 { X = p.X, Y = p.Y, Z = p.Z }));
        var state = new IWaypointProcessor.UnitMovementState();
        state.Paths.Add(new IWaypointProcessor.Path { Segments = { whole } });
        var path = PatrolPathFinder.Find(PatrolPathFinder.Split(state))!;
        Assert.That(path.Points.Count, Is.EqualTo(4));
        Assert.That(path.OwnSpeed, Is.EqualTo(path.Length / 20).Within(0.01f));
    }

    [TestCase(true)]
    [TestCase(false)]
    public void WhoRunsAfterSomebodyIsOnNoPath(bool follows)
    {
        var state = new IWaypointProcessor.UnitMovementState();
        state.Paths.Add(new IWaypointProcessor.Path
        {
            Segments =
            {
                new IWaypointProcessor.Segment(5000, 30, new Vec3(), null) { FinalTarget = follows ? new UniversalGuid { Entry = 1 } : null, Waypoints = { new Vec3 { X = 30 }, new Vec3 { X = 30, Y = 30 } } }
            }
        });
        Assert.That(PatrolPathFinder.Split(state), follows ? Is.Empty : Has.Count.EqualTo(1));
    }

    [Test]
    public void ATurnDoesNotEndTheStay()
    {
        var start = new System.DateTime(2026, 1, 1);
        var state = new IWaypointProcessor.UnitMovementState();
        Vec3 corner = new() { X = 30 }, end = new() { X = 30, Y = 30 };
        // it comes, turns after 1 s and goes 2.5 s later
        foreach (var (second, ms, from, to, facing) in new (double, uint, Vec3, Vec3, float?)[] { (0, 5000, new Vec3(), corner, null), (6, 0, corner, corner, 2f), (8.5, 5000, corner, end, null) })
            state.Paths.Add(new IWaypointProcessor.Path
            {
                PathStartTime = start.AddSeconds(second), IsContinuationAfterPause = true, FirstPacketNumber = (int)second,
                Segments = { new IWaypointProcessor.Segment(ms, 30, from, facing) { Waypoints = { to } } }
            });
        var track = PatrolPathFinder.Split(state).Single();
        Assert.That(track.Points[1], Is.EqualTo(new TrackPoint(new Vector3(30, 0, 0), 3500, 2)));
        Assert.That(track.Stops.Single(), Is.EqualTo(new TrackStop(new Vector3(30, 0, 0), start.AddSeconds(5), start.AddSeconds(8.5), 8)));
    }

    [TestCase(5, 0.2f, ExtractionConfidence.Medium)]
    [TestCase(5, 0.6f, ExtractionConfidence.Low, Description = "seen once, by one which can wander")]
    [TestCase(20, 0.6f, ExtractionConfidence.High, Description = "again and again")]
    public void OneLapOfWhoCanWanderIsNoProof(int steps, float randomRatio, ExtractionConfidence expected) =>
        Assert.That(PatrolPathFinder.Find([Track(Walk(Square, steps))], randomRatio)!.Confidence, Is.EqualTo(expected));

    [Test]
    public void StandingUnitHasNoPath()
    {
        Assert.That(PatrolPathFinder.Find(new[] { Track(new[] { new TrackPoint(default), new TrackPoint(new Vector3(1, 0, 0)) }) }), Is.Null);
        Assert.That(PatrolPathFinder.Find(new List<MovementTrack>()), Is.Null);
    }

    [Test]
    public void WanderingIsNotAPatrol()
    {
        // every move goes from anywhere to anywhere in a circle of 10 yd, with the usual walk there and back by chance
        var random = new System.Random(7);
        for (int run = 0; run < 50; ++run)
        {
            var points = new List<TrackPoint> { new(default) };
            for (int i = 0; i < 12; ++i)
            {
                var angle = random.NextSingle() * 6.28f;
                var next = new Vector3(System.MathF.Cos(angle), System.MathF.Sin(angle), 0) * 10 * random.NextSingle();
                points.Add(new TrackPoint(i % 4 == 3 ? points[^2].Position : next, 4000));
            }
            var path = PatrolPathFinder.Find(new[] { Track(points) });
            Assert.That(path == null || path.Confidence != ExtractionConfidence.High, $"run {run}: {path?.Reason}");
        }
    }

    [Test]
    public void StartsAtTheSpawn()
    {
        var path = PatrolPathFinder.Find(new[] { Track(Walk(Square, 10)) })!;
        var points = PatrolPathFinder.StartAt(path, new Vector3(41, 41, 0));
        Assert.That(points.Count, Is.EqualTo(path.Points.Count));
        Assert.That(Vector3.Distance(points[0].Position, new Vector3(40, 40, 0)), Is.LessThan(2));
    }

    [TestCase(PatrolShape.BackAndForth, 40, 0.8f, true)]
    [TestCase(PatrolShape.BackAndForth, 70, 0.8f, false)]
    [TestCase(PatrolShape.Loop, 49, 12.4f, false, Description = "it went around many times, and fought in between")]
    public void APathHasMostOfTheMovement(PatrolShape shape, int share, float laps, bool isElsewhere) =>
        Assert.That(new PatrolPath { Shape = shape, Points = [], Reason = "", Confidence = ExtractionConfidence.Low, Share = share, Laps = laps }.IsMostlyElsewhere, Is.EqualTo(isElsewhere));

    [TestCase(2.5f, 0u, false, Description = "the joint of two splines")]
    [TestCase(2.5f, 6000u, true, Description = "it stood there")]
    [TestCase(12, 0u, true, Description = "a way of its own")]
    public void AFewStepsBackAndForthAreNotOnThePath(float back, uint waitMs, bool stays)
    {
        Vector3[] corners = [new(0, 0, 0), new(40, 0, 0), new(40 - back, 0, 0), new(40, 0, 0), new(40, 40, 0), new(0, 40, 0)];
        var path = PatrolPathFinder.Find([Track(Walk(corners, 19).Select((p, i) => i % corners.Length == 2 ? p with { WaitMs = waitMs } : p))])!;
        Assert.That(path.Shape, Is.EqualTo(PatrolShape.Loop));
        Assert.That(path.Points.Any(p => Vector3.Distance(p.Position, corners[2]) < 0.5f), Is.EqualTo(stays), string.Join("; ", path.Points));
        AssertCorners(path, Square);
    }
}
