using System;
using System.Collections.Generic;
using System.Linq;

namespace WDE.PacketViewer.Extraction.Movement;

public static partial class PatrolPathFinder
{
    /// <summary>One stop can be seen from two points so far from each other.</summary>
    private const float SameStopYards = 3;

    private static List<TrackPoint> Finalize(List<TrackPoint> lap, PatrolShape shape, List<Observation> observations)
    {
        // the last point of a loop is the first one again
        if (shape == PatrolShape.Loop && lap.Count > 2 && Vector3.Distance(lap[0].Position, lap[^1].Position) <= Tolerance)
            lap.RemoveAt(lap.Count - 1);

        for (int i = 0; i < lap.Count; ++i)
        {
            bool isStop = lap[i].WaitMs is > 0;
            lap[i] = WithStop(lap[i], observations);
            // one stop, seen from two points next to each other: it belongs to the one where the unit really stood
            if (lap[i].WaitMs is > 0 && StopBefore(lap, i) is { } before)
            {
                var other = isStop ? before : i;
                lap[other] = new TrackPoint(lap[other].Position);
            }
        }

        if (shape == PatrolShape.BackAndForth)
        {
            TrimEnd(lap, 0, 1);
            TrimEnd(lap, ^1, ^2);
        }
        lap = Simplify(lap, SimplifyTolerance);

        if (shape == PatrolShape.BackAndForth)
            for (int i = lap.Count - 2; i >= 1; --i)
                lap.Add(lap[i]);
        return lap;
    }

    /// <summary>The point before, so close that it is of the same stop. null = there is none.</summary>
    private static int? StopBefore(List<TrackPoint> lap, int index)
    {
        // (there can be points between the two where it didn't stop)
        for (int i = index - 1; i >= 0 && Vector3.Distance(lap[i].Position, lap[index].Position) <= SameStopYards; --i)
            if (lap[i].WaitMs is > 0)
                return i;
        return null;
    }

    /// <summary>The cut can be a bit behind the place where the unit turned: two points at one end, keep the one it stood at.</summary>
    private static void TrimEnd(List<TrackPoint> lap, Index end, Index next)
    {
        if (lap.Count < 3 || Vector3.Distance(lap[end].Position, lap[next].Position) > Tolerance)
            return;
        lap.RemoveAt((lap[end].WaitMs is > 0 && lap[next].WaitMs is not > 0 ? next : end).GetOffset(lap.Count));
    }

    /// <summary>How long the unit stands at a point: the median of all its passes. A stop made in less than half of the
    /// passes is not a part of the path.</summary>
    private static TrackPoint WithStop(TrackPoint point, List<Observation> observations)
    {
        const float near = 1.5f;
        var waits = new List<uint>();
        float? orientation = null;
        foreach (var observation in observations)
        {
            if (!observation.Bounds.CanBeWithin(near, point.Position))
                continue;
            var track = observation.Track;
            bool inside = false;
            uint wait = 0;
            bool known = true;
            void Leave()
            {
                if (inside && known)
                    waits.Add(wait);
                inside = false;
                wait = 0;
                known = true;
            }

            for (int i = 0; i < track.Points.Count; ++i)
            {
                var p = track.Points[i];
                if (Vector3.Distance(p.Position, point.Position) <= near)
                {
                    inside = true;
                    if (p.WaitMs is { } ms)
                        wait = Math.Max(wait, ms);
                    else
                        known = false;
                    if (p.WaitMs is > 0)
                        orientation ??= p.Orientation;
                    continue;
                }
                Leave();
                // passed between two points
                if (i + 1 < track.Points.Count && Vector3.Distance(track.Points[i + 1].Position, point.Position) > near &&
                    DistanceToSegment(point.Position, p.Position, track.Points[i + 1].Position) <= near)
                    waits.Add(0);
            }
            Leave();
        }
        if (waits.Count == 0)
            return new TrackPoint(point.Position);
        waits.Sort();
        var median = waits[waits.Count / 2];
        return new TrackPoint(point.Position, median, median > 0 ? orientation : null);
    }

    /// <summary>Drops the points which change nothing: closer to the line between their neighbours than the tolerance.
    /// Stops stay.</summary>
    private static List<TrackPoint> Simplify(List<TrackPoint> points, float tolerance)
    {
        if (points.Count <= 2)
            return points;
        var keep = new bool[points.Count];
        keep[0] = keep[^1] = true;
        for (int i = 0; i < points.Count; ++i)
            keep[i] |= points[i].WaitMs is > 0;

        var stack = new Stack<(int from, int to)>();
        int previous = 0;
        for (int i = 1; i < points.Count; ++i)
            if (keep[i])
            {
                stack.Push((previous, i));
                previous = i;
            }
        while (stack.TryPop(out var range))
        {
            float max = tolerance;
            int index = -1;
            for (int i = range.from + 1; i < range.to; ++i)
            {
                var distance = DistanceToSegment(points[i].Position, points[range.from].Position, points[range.to].Position);
                if (distance > max)
                {
                    max = distance;
                    index = i;
                }
            }
            if (index < 0)
                continue;
            keep[index] = true;
            stack.Push((range.from, index));
            stack.Push((index, range.to));
        }

        var result = new List<TrackPoint>();
        for (int i = 0; i < points.Count; ++i)
        {
            if (!keep[i])
                continue;
            if (result.Count > 0 && Vector3.Distance(result[^1].Position, points[i].Position) < tolerance)
            {
                // two points at one place: the one with the stop stays
                if (points[i].WaitMs is > 0 && result[^1].WaitMs is not > 0)
                    result[^1] = points[i];
                continue;
            }
            result.Add(points[i]);
        }
        return result;
    }

    public static float DistanceToSegment(Vector3 point, Vector3 a, Vector3 b)
    {
        var ab = b - a;
        var lengthSquared = ab.LengthSquared();
        var t = lengthSquared <= 0 ? 0 : Math.Clamp(Vector3.Dot(point - a, ab) / lengthSquared, 0, 1);
        return Vector3.Distance(point, a + ab * t);
    }

    /// <summary>Starts the lap at the point closest to a position (the spawn).</summary>
    public static List<TrackPoint> StartAt(PatrolPath path, Vector3 position)
    {
        if (path.Shape == PatrolShape.Partial)
            return path.Points;
        int start = 0;
        for (int i = 1; i < path.Points.Count; ++i)
            if (Vector3.DistanceSquared(path.Points[i].Position, position) < Vector3.DistanceSquared(path.Points[start].Position, position))
                start = i;
        return path.Points.Skip(start).Concat(path.Points.Take(start)).ToList();
    }

    /// <summary>The way there of a path which goes back and forth, without the way back.</summary>
    /// <param name="path">all of it</param>
    /// <param name="near">it begins at the end which is closer to that place</param>
    public static List<TrackPoint> OneWay(PatrolPath path, Vector3 near)
    {
        var there = path.Points.Take(path.Points.Count / 2 + 1).ToList();
        if (Vector3.DistanceSquared(there[^1].Position, near) < Vector3.DistanceSquared(there[0].Position, near))
            there.Reverse();
        return there;
    }

    public static float DistanceTo(IReadOnlyList<TrackPoint> points, Vector3 position)
    {
        var best = points.Count > 0 ? Vector3.Distance(points[0].Position, position) : float.MaxValue;
        for (int i = 1; i < points.Count; ++i)
            best = Math.Min(best, DistanceToSegment(position, points[i - 1].Position, points[i].Position));
        return best;
    }
}
