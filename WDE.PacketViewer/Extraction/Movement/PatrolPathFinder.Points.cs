using System;
using System.Collections.Generic;
using System.Linq;

namespace WDE.PacketViewer.Extraction.Movement;

public static partial class PatrolPathFinder
{
    /// <summary>One stop can be seen from two points so far from each other.</summary>
    private const float SameStopYards = 3;
    /// <summary>A unit this close to a point is there.</summary>
    private const float AtStopYards = 1.5f;
    /// <summary>So far a spline can begin behind the end of the one before it.</summary>
    private const float LongestKink = 3;
    /// <summary>In radians: it looks to the same side.</summary>
    private const float SameFacing = 0.1f;
    /// <summary>It is no stop when it was only seen there for less, the server tells a move a bit too late.</summary>
    private const uint LeastStayMs = 3000;

    private static List<TrackPoint> Finalize(List<TrackPoint> lap, PatrolShape shape, List<Observation> observations)
    {
        // the last point of a loop is the first one again
        if (shape == PatrolShape.Loop && lap.Count > 2 && Vector3.Distance(lap[0].Position, lap[^1].Position) <= Tolerance)
            lap.RemoveAt(lap.Count - 1);

        bool hasWayBack = shape == PatrolShape.BackAndForth;
        if (hasWayBack)
            AddStopsOfOtherPasses(lap, observations);
        for (int i = 0; i < lap.Count; ++i)
        {
            bool isStop = lap[i].WaitMs is > 0 || lap[i].AtLeastMs >= LeastStayMs;
            lap[i] = hasWayBack ? WithStopOfEitherWay(lap, i, observations) : WithStop(lap[i], observations, shape == PatrolShape.Loop ? HeadingOfVisit(lap, i) : null);
            // one stop, seen from two points next to each other: it belongs to the one where the unit really stood
            if (lap[i].WaitMs is > 0 && StopBefore(lap, i) is { } before)
            {
                var other = isStop ? before : i;
                lap[other] = new TrackPoint(lap[other].Position);
            }
        }

        if (hasWayBack)
        {
            TrimEnd(lap, 0, 1);
            TrimEnd(lap, ^1, ^2);
        }
        lap = Simplify(lap, SimplifyTolerance);
        if (!hasWayBack)
            DropKinks(lap);
        // the lap began in the middle of a stop: it is at the end once more
        if (shape == PatrolShape.Loop && lap.Count > 2 && Vector3.Distance(lap[0].Position, lap[^1].Position) <= SimplifyTolerance)
            lap.RemoveAt(lap[^1].WaitMs is > 0 && lap[0].WaitMs is not > 0 ? 0 : lap.Count - 1);

        return hasWayBack ? WithWayBack(lap, observations) : lap;
    }

    /// <summary>The unit can stop at a place only on its way there, or only on its way back.</summary>
    private static List<TrackPoint> WithWayBack(List<TrackPoint> there, List<Observation> observations)
    {
        var lap = new List<TrackPoint>(there);
        for (int i = there.Count - 2; i >= 1; --i)
        {
            if (there[i].WaitMs is not > 0)
            {
                lap.Add(there[i]);
                continue;
            }
            var heading = HeadingAt(there, i);
            lap[i] = WithStop(there[i], observations, heading);
            lap.Add(WithStop(there[i], observations, -heading));
        }
        return lap;
    }

    /// <summary>A loop can come twice to one place, and stop there only one time: where the unit comes from tells the two apart.</summary>
    /// <returns>the direction which only this visit has, null = the loop is there once</returns>
    private static Vector3? HeadingOfVisit(List<TrackPoint> lap, int i)
    {
        for (int j = 0; j < lap.Count; ++j)
            if (j != i && Vector3.Distance(lap[i].Position, lap[j].Position) <= AtStopYards && ArrivalAt(i) is { } here && ArrivalAt(j) is { } there && Vector3.Distance(here, there) > SameFacing)
                return here - there;
        return null;

        Vector3? ArrivalAt(int index)
        {
            var way = lap[index].Position - lap[(index + lap.Count - 1) % lap.Count].Position;
            return way.Length() > AtStopYards ? Vector3.Normalize(way) : null;
        }
    }

    private static Vector3 HeadingAt(List<TrackPoint> lap, int i) => lap[i + 1].Position - lap[i - 1].Position;

    private static TrackPoint WithStopOfEitherWay(List<TrackPoint> lap, int i, List<Observation> observations)
    {
        if (i == 0 || i == lap.Count - 1)
            return WithStop(lap[i], observations);
        var heading = HeadingAt(lap, i);
        var there = WithStop(lap[i], observations, heading);
        return there.WaitMs is > 0 ? there : WithStop(lap[i], observations, -heading);
    }

    /// <summary>The lap is one pass of the way: where the unit stood in the others can be a place without a point.</summary>
    private static void AddStopsOfOtherPasses(List<TrackPoint> lap, List<Observation> observations)
    {
        foreach (var stop in observations.SelectMany(o => o.Track.Points).Where(p => p.WaitMs is > 0))
        {
            if (lap.Exists(p => Vector3.Distance(p.Position, stop.Position) <= AtStopYards))
                continue;
            for (int i = 1; i < lap.Count; ++i)
            {
                if (DistanceToSegment(stop.Position, lap[i - 1].Position, lap[i].Position) > SimplifyTolerance)
                    continue;
                lap.Insert(i, new TrackPoint(stop.Position));
                break;
            }
        }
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

    /// <summary>A few steps back and forth again are no way of the unit: two splines were joined there. Stops stay.</summary>
    private static void DropKinks(List<TrackPoint> lap)
    {
        for (int i = lap.Count - 2; i >= 1; --i)
        {
            if (i + 1 >= lap.Count || lap[i].WaitMs is > 0 || Vector3.Distance(lap[i - 1].Position, lap[i + 1].Position) > SimplifyTolerance ||
                Vector3.Distance(lap[i - 1].Position, lap[i].Position) > LongestKink)
                continue;
            var again = lap[i - 1].WaitMs is > 0 ? i + 1 : i - 1;
            lap.RemoveAt(Math.Max(i, again));
            lap.RemoveAt(Math.Min(i, again));
        }
    }

    /// <summary>Two points at one end: keep the one the unit stood at, else the last one.</summary>
    private static void TrimEnd(List<TrackPoint> lap, Index end, Index next)
    {
        if (lap.Count < 3 || Vector3.Distance(lap[end].Position, lap[next].Position) > Tolerance)
            return;
        lap.RemoveAt((lap[next].WaitMs is > 0 && lap[end].WaitMs is not > 0 ? end : next).GetOffset(lap.Count));
    }

    /// <summary>The unit was at a point once.</summary>
    /// <param name="WaitMs">how long it stood there</param>
    /// <param name="Orientation">when it stood there</param>
    /// <param name="Heading">where it came from there, or went to when it was seen there first</param>
    private readonly record struct Pass(uint WaitMs, float? Orientation, Vector3 Heading);

    /// <summary>How long the unit stands at a point: the median of all its passes. A stop made in less than half of the
    /// passes is not a part of the path.</summary>
    /// <param name="point">of the path</param>
    /// <param name="observations">of the unit</param>
    /// <param name="heading">only the passes in this direction count, when there are some; null = all of them</param>
    private static TrackPoint WithStop(TrackPoint point, List<Observation> observations, Vector3? heading = null)
    {
        var passes = new List<Pass>();
        foreach (var observation in observations)
            if (observation.Bounds.CanBeWithin(AtStopYards, point.Position))
                AddPasses(passes, point.Position, observation.Track.Points);
        if (heading is { } way && passes.Exists(p => Vector3.Dot(p.Heading, way) > 0))
            passes.RemoveAll(p => Vector3.Dot(p.Heading, way) <= 0);
        if (passes.Count == 0)
            return StoodAtLeast(point.Position, observations);
        var orientation = passes.Find(p => p.Orientation != null).Orientation;
        if (orientation is { } facing && passes.Exists(p => p.Orientation is { } other && MathF.Abs(MathF.IEEERemainder(other - facing, MathF.Tau)) > SameFacing))
            orientation = null;
        passes.Sort((a, b) => a.WaitMs.CompareTo(b.WaitMs));
        var median = passes[passes.Count / 2].WaitMs;
        return new TrackPoint(point.Position, median, median > 0 ? orientation : null) { Spread = StaySpread.Of([.. passes.Select(p => p.WaitMs)]) };
    }

    /// <summary>Nobody saw it come there and go on, but it can have been seen standing there for a long time.</summary>
    private static TrackPoint StoodAtLeast(Vector3 position, List<Observation> observations)
    {
        var longest = default(TrackPoint);
        foreach (var observation in observations)
            if (observation.Track.Points[^1] is var last && last.AtLeastMs > longest.AtLeastMs && Vector3.Distance(last.Position, position) <= AtStopYards)
                longest = last;
        return longest.AtLeastMs < LeastStayMs ? new TrackPoint(position) : new TrackPoint(position, longest.AtLeastMs, longest.Orientation) { AtLeastMs = longest.AtLeastMs };
    }

    /// <summary>Only the ones whose wait is known: seen from the beginning to the end.</summary>
    private static void AddPasses(List<Pass> passes, Vector3 position, List<TrackPoint> track)
    {
        for (int i = 0; i < track.Count; ++i)
        {
            if (!IsThere(i))
            {
                // passed between two points
                if (i + 1 < track.Count && !IsThere(i + 1) && DistanceToSegment(position, track[i].Position, track[i + 1].Position) <= AtStopYards)
                    passes.Add(new Pass(0, null, track[i + 1].Position - track[i].Position));
                continue;
            }

            int first = i;
            uint? wait = 0;
            float? orientation = null;
            for (; i < track.Count && IsThere(i); ++i)
            {
                wait = track[i].WaitMs is { } ms && wait is { } longest ? Math.Max(longest, ms) : null;
                if (track[i].WaitMs is > 0)
                    orientation ??= track[i].Orientation;
            }
            --i;
            if (wait is { } known)
                passes.Add(new Pass(known, orientation, first > 0 ? track[first].Position - track[first - 1].Position
                    : i + 1 < track.Count ? track[i + 1].Position - track[i].Position : default));
        }

        bool IsThere(int i) => Vector3.Distance(track[i].Position, position) <= AtStopYards;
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
