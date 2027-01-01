using System;
using System.Collections.Generic;

namespace WDE.PacketViewer.Extraction.Movement;

/// <summary>A place a unit passed. <see cref="WaitMs"/> = how long it stood there, null when it is not known (the
/// observation ended there).</summary>
public readonly record struct TrackPoint(Vector3 Position, uint? WaitMs = 0, float? Orientation = null)
{
    /// <summary>It stood there for at least so long, until it fought or was out of sight.</summary>
    public uint AtLeastMs { get; init; }

    /// <summary>The shortest and the longest time, when it did not stay equally long each time. null = it did, or it was there too rarely to tell.</summary>
    public StaySpread? Spread { get; init; }
}

/// <summary>How long a unit stood at the same place, in milliseconds.</summary>
public readonly record struct StaySpread(uint Shortest, uint Longest)
{
    /// <summary>Less is only the way on which it came.</summary>
    private const uint LeastMs = 2000;
    private const int EnoughPasses = 3;
    /// <summary>In percent of the usual time.</summary>
    private const int LeastPct = 20;

    /// <param name="sorted">all times, the shortest first</param>
    /// <returns>null = always as long, or seen too rarely</returns>
    public static StaySpread? Of(IReadOnlyList<uint> sorted) => sorted.Count >= EnoughPasses && sorted[0] > 0 && sorted[^1] - sorted[0] is var spread && spread >= LeastMs
        && (ulong)spread * 100 >= (ulong)sorted[sorted.Count / 2] * LeastPct ? new StaySpread(sorted[0], sorted[^1]) : null;
}

/// <summary>A unit came to a place, stood there and went on.</summary>
/// <param name="Position">of the place</param>
/// <param name="From">when it came</param>
/// <param name="To">when it went on</param>
/// <param name="ToPacket">the one with the next move</param>
public readonly record struct TrackStop(Vector3 Position, DateTime From, DateTime To, int ToPacket);

/// <summary>One uninterrupted observation of a moving unit.</summary>
public sealed class MovementTrack
{
    public List<TrackPoint> Points { get; } = new();
    /// <summary>Seen from their beginning to their end.</summary>
    public List<TrackStop> Stops { get; } = [];
    /// <summary>The server sent the whole path as one cyclic spline: the points are exactly one lap.</summary>
    public bool IsCyclic { get; init; }
    /// <summary>Of a cyclic one: it goes through the air or the water.</summary>
    public bool Flies { get; init; }
    /// <summary>So many parts of it were curves, and so many straight lines.</summary>
    public int Curves { get; set; }
    public int Lines { get; set; }
    public int FirstPacket { get; init; }
    /// <summary>The index of the sniff.</summary>
    public int Sniff { get; set; }
    public float MoveSeconds { get; set; }
    /// <summary>When it came to the last point, and nobody saw it go on. Null = it did not only stand there then.</summary>
    public DateTime? StandsSince { get; set; }
    public float Length => PatrolPathFinder.LengthOf(Points);
}

public enum PatrolShape
{
    Loop,
    BackAndForth,
    /// <summary>Only a part of the path was seen, it does not close.</summary>
    Partial
}

public enum ExtractionConfidence
{
    Low,
    Medium,
    High
}

public sealed class PatrolPath
{
    public required PatrolShape Shape { get; init; }
    public required ExtractionConfidence Confidence { get; init; }
    /// <summary>It goes back and forth, but only one of the ends was seen.</summary>
    public bool HasUnseenEnd { get; init; }
    /// <summary>One lap. After the last point the unit goes to the first one.</summary>
    public required List<TrackPoint> Points { get; init; }
    public required string Reason { get; init; }
    /// <summary>So many laps were seen, null = the server sent all of it at once.</summary>
    public float? Laps { get; init; }
    /// <summary>In percent: so much of what was seen of the unit is on the path. null = the server sent all of it at once</summary>
    public int? Share { get; init; }
    private const int LeastShare = 60;
    private const float SureLaps = 2;
    /// <summary>It was more often somewhere else than on the path, and nobody saw it go around again and again: it wanders, flees or fights.</summary>
    public bool IsMostlyElsewhere => Share < LeastShare && !(Shape == PatrolShape.Loop && Laps >= SureLaps);
    /// <summary>A bit more than one lap is only the inexact end of it.</summary>
    private const float OneLap = 1.1f;
    /// <summary>Nobody saw it walk any of it again.</summary>
    public bool WasWalkedOnce => Laps <= OneLap;
    /// <summary>It turned to ever new places within a small area: that is random movement, the way it happened to take is no path.</summary>
    public bool IsWandering { get; init; }
    public float Length { get; init; }
    /// <summary>Yards per second while moving, 0 = unknown.</summary>
    public float Speed { get; init; }
    /// <summary>The server sent all of it at once: it goes through the points without a stop, and in the air when they are there.</summary>
    public bool IsCyclic { get; init; }
    /// <summary>Of a cyclic one: it goes through the air or the water.</summary>
    public bool Flies { get; init; }
    /// <summary>It goes through its points in curves.</summary>
    public bool IsSmooth { get; init; }
    /// <summary>What the server sent as one spline has a speed of its own, null = it goes as fast as the creature usually does.</summary>
    public float? OwnSpeed => IsCyclic && Speed > 0 ? MathF.Round(Speed, 2) : null;
    /// <summary>Of one which goes back and forth: it stands at the same places on its way there and on its way back.</summary>
    public bool StopsAreSameBothWays
    {
        get
        {
            for (int i = 1; i < Points.Count / 2; ++i)
                if (Points[i].WaitMs != Points[^i].WaitMs)
                    return false;
            return true;
        }
    }

    /// <summary>In so many parts the curve between two points is measured.</summary>
    private const int CurveParts = 16;

    /// <summary>In yards, how far away a place is from the way: closed splines go through their points in curves.</summary>
    public float DistanceTo(Vector3 place)
    {
        if (!IsCyclic)
            return PatrolPathFinder.DistanceTo(Points, place);
        var nearest = float.MaxValue;
        var before = Points[0].Position;
        for (int i = 0; i < Points.Count; ++i)
            for (int part = 1; part <= CurveParts; ++part)
            {
                var next = CurveAt(i, part / (float)CurveParts);
                nearest = MathF.Min(nearest, PatrolPathFinder.DistanceToSegment(place, before, next));
                before = next;
            }
        return nearest;
    }

    /// <summary>The Catmull-Rom curve, like the server and the client follow it.</summary>
    /// <param name="index">of the point where the part begins</param>
    /// <param name="t">0 = there, 1 = at the next point</param>
    private Vector3 CurveAt(int index, float t)
    {
        Vector3 At(int i) => Points[(i + Points.Count) % Points.Count].Position;
        var (a, b, c, d) = (At(index - 1), At(index), At(index + 1), At(index + 2));
        return 0.5f * (2 * b + (c - a) * t + (2 * a - 5 * b + 4 * c - d) * t * t + (3 * b - a - 3 * c + d) * t * t * t);
    }

    /// <summary>The points of a circle are that close to it, in yards.</summary>
    private const float CircleTolerance = 0.5f;
    /// <summary>Fewer points can be any shape.</summary>
    private const int LeastCirclePoints = 6;

    /// <summary>In yards, null = the way is no circle. The server makes circles by itself, nobody placed their points.</summary>
    public float? CircleRadius()
    {
        if (!IsCyclic || Points.Count < LeastCirclePoints)
            return null;
        var center = Vector3.Zero;
        foreach (var point in Points)
            center += point.Position / Points.Count;
        var radius = Vector3.Distance(Points[0].Position, center);
        foreach (var point in Points)
            if (MathF.Abs(Vector3.Distance(point.Position, center) - radius) > CircleTolerance)
                return null;
        return radius;
    }

    /// <summary>Creatures walk with 2.5 yd/s and run with 7 by default.</summary>
    public const float RunSpeed = 4.5f;
    public bool IsRun => Speed > RunSpeed;

    /// <summary>In yards: a creature comes back to its very home.</summary>
    private const float AtHome = 1;

    /// <summary>It was only seen running home, like after a fight.</summary>
    /// <param name="home">the place of its spawn</param>
    public bool IsRunTo(Vector3 home) => Shape == PatrolShape.Partial && IsRun && Vector3.Distance(Points[^1].Position, home) <= AtHome;
}
