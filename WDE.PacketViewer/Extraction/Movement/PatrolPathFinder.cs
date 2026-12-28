using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using WDE.PacketViewer.Processing.Processors;
using WowPacketParser.Proto;

namespace WDE.PacketViewer.Extraction.Movement;

/// <summary>A place a unit passed. <see cref="WaitMs"/> = how long it stood there, null when it is not known (the
/// observation ended there).</summary>
public readonly record struct TrackPoint(Vector3 Position, uint? WaitMs = 0, float? Orientation = null);

/// <summary>One uninterrupted observation of a moving unit.</summary>
public sealed class MovementTrack
{
    public List<TrackPoint> Points { get; } = new();
    /// <summary>The server sent the whole path as one cyclic spline: the points are exactly one lap.</summary>
    public bool IsCyclic { get; init; }
    public int FirstPacket { get; init; }
    public float MoveSeconds { get; set; }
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
    /// <summary>One lap. After the last point the unit goes to the first one.</summary>
    public required List<TrackPoint> Points { get; init; }
    public required string Reason { get; init; }
    public float Length { get; init; }
    /// <summary>Yards per second while moving, 0 = unknown.</summary>
    public float Speed { get; init; }
}

/// <summary>
/// Finds the path a creature repeats. The server sends many splines per lap, with points added by its path finding, and
/// the player sees only parts of the walk. So the observations are compared by their shape, not by their points: every
/// track is resampled to equal distances, overlapping tracks are joined, then the walk is searched for a period (a loop)
/// or for a place where it turns back.
/// </summary>
public static class PatrolPathFinder
{
    /// <summary>Two passes over the same place differ by at most this many yards.</summary>
    private const float Tolerance = 2.5f;
    private const float MinTolerance = 0.75f;
    /// <summary>An area that many times as wide as the tolerance is small.</summary>
    private const float AreaPerTolerance = 15;
    private const float MinLoopYards = 20;
    /// <summary>Less is no part of a path.</summary>
    private const float MinPartYards = 8;
    private const float MinOverlap = 12;
    private const float MinExtent = 5;
    /// <summary>The diameter of usual random movement.</summary>
    private const float WanderExtent = 40;
    private const float MaxGap = 4;
    /// <summary>Pauses up to this are network delay between splines.</summary>
    private const uint MinWaitMs = 800;
    /// <summary>Longer pauses are something else: a scene, a conversation, the player being far away.</summary>
    private const uint MaxWaitMs = 5 * 60 * 1000;
    private const float SimplifyTolerance = 0.5f;
    private const int MaxSamples = 6000;
    private const int MaxTracks = 60;

    // ---- observations ------------------------------------------------------------------------------

    public static List<MovementTrack> Split(IWaypointProcessor.UnitMovementState state)
    {
        var tracks = new List<MovementTrack>();
        MovementTrack? track = null;
        DateTime? lastEnd = null;

        void Finish()
        {
            if (track is { Points.Count: >= 2 })
            {
                track.Points[^1] = track.Points[^1] with { WaitMs = null };
                tracks.Add(track);
            }
            track = null;
        }

        foreach (var path in state.Paths)
        {
            if (path.Segments.Count == 0)
                continue;
            if (path.Segments.Count == 1 && (path.Segments[0].Flags & UniversalSplineFlag.Cyclic) != 0 && path.Segments[0].Waypoints.Count >= 3)
            {
                Finish();
                var cyclic = new MovementTrack { IsCyclic = true, FirstPacket = path.FirstPacketNumber, MoveSeconds = path.TotalMoveTime / 1000f };
                foreach (var waypoint in path.Segments[0].Waypoints)
                    AddPoint(cyclic, ToVector(waypoint));
                // it ends where it begins
                if (cyclic.Points.Count > 3 && Vector3.DistanceSquared(cyclic.Points[^1].Position, cyclic.Points[0].Position) < 0.01f)
                    cyclic.Points.RemoveAt(cyclic.Points.Count - 1);
                tracks.Add(cyclic);
                continue;
            }

            var start = ToVector(path.Segments[0].InitialNpcPosition);
            if (track != null && (!path.IsContinuationAfterPause || path.IsFirstPathAfterCombat || path.IsFirstPathAfterSpawn ||
                                  Vector3.Distance(track.Points[^1].Position, start) > MaxGap))
                Finish();

            if (track == null)
            {
                track = new MovementTrack { FirstPacket = path.FirstPacketNumber };
                // the unit stood here for a time nobody saw the beginning of
                track.Points.Add(new TrackPoint(start, null));
            }
            else if (lastEnd.HasValue)
            {
                var wait = (path.PathStartTime - lastEnd.Value).TotalMilliseconds;
                if (wait >= MinWaitMs)
                    track.Points[^1] = track.Points[^1] with { WaitMs = wait <= MaxWaitMs ? (uint)wait : null };
            }

            foreach (var segment in path.Segments)
            {
                if (segment.JumpGravity.HasValue)
                {
                    // a jump is a script, not a patrol
                    Finish();
                    break;
                }
                track ??= new MovementTrack { FirstPacket = path.FirstPacketNumber };
                foreach (var waypoint in segment.Waypoints)
                    AddPoint(track, ToVector(waypoint));
                if (segment.FinalOrientation.HasValue && track.Points.Count > 0)
                    track.Points[^1] = track.Points[^1] with { Orientation = segment.FinalOrientation };
                track.MoveSeconds += segment.MoveTime / 1000f;
            }
            lastEnd = path.PathStartTime + TimeSpan.FromMilliseconds(path.TotalMoveTime);
        }
        Finish();
        return tracks;
    }

    private static void AddPoint(MovementTrack track, Vector3 position)
    {
        if (track.Points.Count > 0 && Vector3.DistanceSquared(track.Points[^1].Position, position) < 0.01f)
            return;
        track.Points.Add(new TrackPoint(position));
    }

    private static Vector3 ToVector(Vec3 v) => new(v.X, v.Y, v.Z);

    public static float LengthOf(IReadOnlyList<TrackPoint> points)
    {
        float length = 0;
        for (int i = 1; i < points.Count; ++i)
            length += Vector3.Distance(points[i - 1].Position, points[i].Position);
        return length;
    }

    // ---- a walk with equal distances between its samples ----------------------------------------------

    private sealed class Walk
    {
        public required List<TrackPoint> Points { get; init; }
        public required float[] Distances { get; init; }
        public required Vector3[] Samples { get; init; }
        public required float Step { get; init; }
        public float Length => Distances[^1];

        public static Walk Create(List<TrackPoint> points, float step)
        {
            var distances = new float[points.Count];
            for (int i = 1; i < points.Count; ++i)
                distances[i] = distances[i - 1] + Vector3.Distance(points[i - 1].Position, points[i].Position);

            var samples = new Vector3[(int)(distances[^1] / step) + 1];
            int segment = 0;
            for (int i = 0; i < samples.Length; ++i)
            {
                samples[i] = PositionAt(points, distances, i * step, ref segment);
            }
            return new Walk { Points = points, Distances = distances, Samples = samples, Step = step };
        }

        private static Vector3 PositionAt(List<TrackPoint> points, float[] distances, float at, ref int segment)
        {
            while (segment < points.Count - 2 && distances[segment + 1] < at)
                ++segment;
            if (points.Count == 1)
                return points[0].Position;
            var length = distances[segment + 1] - distances[segment];
            var t = length <= 0 ? 0 : Math.Clamp((at - distances[segment]) / length, 0, 1);
            return Vector3.Lerp(points[segment].Position, points[segment + 1].Position, t);
        }

        /// <summary>The points between two distances, with new points at the cuts.</summary>
        public List<TrackPoint> Cut(float from, float to)
        {
            var result = new List<TrackPoint>();
            int segment = 0;
            result.Add(new TrackPoint(PositionAt(Points, Distances, from, ref segment)));
            for (int i = 0; i < Points.Count; ++i)
                if (Distances[i] > from + 0.05f && Distances[i] < to - 0.05f)
                    result.Add(Points[i]);
                else if (Math.Abs(Distances[i] - from) <= 0.05f)
                    result[0] = Points[i];
            segment = 0;
            var end = Array.FindIndex(Distances, d => Math.Abs(d - to) <= 0.05f);
            result.Add(end >= 0 ? Points[end] : new TrackPoint(PositionAt(Points, Distances, to, ref segment)));
            return result;
        }
    }

    /// <summary>A track with what each candidate path needs of it, calculated once per search.</summary>
    private sealed class Observation(MovementTrack track)
    {
        public MovementTrack Track { get; } = track;
        public TrackBounds Bounds { get; } = TrackBounds.Of(track.Points);
        public float Length { get; } = track.Length;
        public Vector3[] Samples => field ??= Walk.Create(Track.Points, Math.Max(1, Length / MaxSamples)).Samples;
    }

    /// <summary>Whether a position is on a path. Positions are asked in the order they were walked: the segment of the
    /// last one is tried first.</summary>
    private ref struct PathProximity(List<TrackPoint> path, float tolerance)
    {
        private readonly TrackBounds bounds = TrackBounds.Of(path);
        private int lastSegment = 1;

        public bool Contains(Vector3 position)
        {
            if (!bounds.CanBeWithin(tolerance, position))
                return false;
            if (path.Count == 1)
                return Vector3.Distance(path[0].Position, position) <= tolerance;
            if (IsOnSegment(lastSegment, position))
                return true;
            for (int i = 1; i < path.Count; ++i)
            {
                if (!IsOnSegment(i, position))
                    continue;
                lastSegment = i;
                return true;
            }
            return false;
        }

        private readonly bool IsOnSegment(int i, Vector3 position) =>
            DistanceToSegment(position, path[i - 1].Position, path[i].Position) <= tolerance;
    }

    private static bool Near(Vector3 a, Vector3 b) => Vector3.DistanceSquared(a, b) <= Tolerance * Tolerance;

    // ---- search --------------------------------------------------------------------------------------

    /// <summary>A unit which wanders around walks there and back by chance too, but then goes somewhere else.</summary>
    private static ExtractionConfidence LimitOf(PatrolShape shape, float fit, float laps, float extent)
    {
        if (shape == PatrolShape.Partial || fit < 0.75f)
            return ExtractionConfidence.Low;
        // random movement stays in a small area
        bool isSmall = extent < WanderExtent;
        if (fit >= 0.9f && laps >= (isSmall ? 3 : 1.5f))
            return ExtractionConfidence.High;
        return laps >= (isSmall ? 2 : 0.9f) ? ExtractionConfidence.Medium : ExtractionConfidence.Low;
    }

    /// <summary>Which part of everything seen is on the path, and how many laps that is.</summary>
    private static (float fit, float laps) Evidence(List<TrackPoint> lap, PatrolShape shape, float length, List<Observation> observations)
    {
        if (observations.Any(o => o.Track.IsCyclic))
            return (1, 3);
        var closed = shape == PatrolShape.Partial ? lap : lap.Append(lap[0]).ToList();
        // in a small area a wide path would cover everything
        var tolerance = Math.Clamp(Extent(lap.Select(p => p.Position).ToArray()) / AreaPerTolerance, MinTolerance, Tolerance);
        float seen = 0, onPath = 0;
        var path = new PathProximity(closed, tolerance);
        foreach (var observation in observations)
        {
            var matched = 0;
            foreach (var sample in observation.Samples)
                if (path.Contains(sample))
                    ++matched;
            seen += observation.Length;
            onPath += observation.Length * matched / observation.Samples.Length;
        }
        return (seen > 0 ? onPath / seen : 0, length > 0 ? onPath / length : 0);
    }

    /// <summary>The path walked in these observations, or null when the unit hardly moved. Observations of several
    /// sniffs, or of several lives of one spawn, can be given together.</summary>
    public static PatrolPath? Find(IReadOnlyList<MovementTrack> observations)
    {
        var tracks = observations.Where(t => t.Points.Count >= 2 && t.Length >= 3).ToList();
        if (tracks.Count == 0)
            return null;

        var speeds = tracks.Where(t => t.MoveSeconds > 1).Select(t => t.Length / t.MoveSeconds).Order().ToList();
        var speed = speeds.Count > 0 ? speeds[speeds.Count / 2] : 0;

        var observed = tracks.ConvertAll(t => new Observation(t));
        PatrolPath Result(PatrolShape shape, ExtractionConfidence confidence, List<TrackPoint> lap, string reason)
        {
            lap = Finalize(lap, shape, observed);
            var length = LengthOf(lap) + (shape == PatrolShape.Partial ? 0 : Vector3.Distance(lap[0].Position, lap[^1].Position));
            var (fit, laps) = Evidence(lap, shape, length, observed);
            var limit = LimitOf(shape, fit, laps, Extent(lap.Select(p => p.Position).ToArray()));
            return new PatrolPath
            {
                Shape = shape, Confidence = confidence < limit ? confidence : limit, Points = lap, Speed = speed, Length = length,
                Reason = $"{reason}; {fit * 100:0}% of the seen movement is on this path, {laps:0.0} laps walked"
            };
        }

        if (tracks.Where(t => t.IsCyclic).MaxBy(t => t.Length) is { } cyclic)
            return Result(PatrolShape.Loop, ExtractionConfidence.High, cyclic.Points, "sent as a cyclic spline");

        PatrolPath? best = null;
        foreach (var points in Join(tracks))
        {
            var length = LengthOf(points);
            var walk = Walk.Create(points, Math.Max(1, length / MaxSamples));
            if (Extent(walk.Samples) < MinExtent)
                continue;
            if (FindLap(walk) is not { } found)
                continue;
            var path = Result(found.shape, found.confidence, found.lap, found.reason);
            if (path.Points.Count >= 2 && (best == null || path.Confidence > best.Confidence ||
                                          path.Confidence == best.Confidence && path.Length > best.Length))
                best = path;
        }
        return best;
    }

    private static (PatrolShape shape, ExtractionConfidence confidence, List<TrackPoint> lap, string reason)? FindLap(Walk walk)
    {
        var samples = walk.Samples;
        var step = walk.Step;
        int n = samples.Length;

        // 1. a period: everything from some moment on is the same as one lap earlier
        int minLag = (int)MathF.Ceiling(8 / step);
        for (int lag = minLag; lag < n - (int)(MinOverlap / step); ++lag)
        {
            int matched = 0;
            for (int t = n - lag - 1; t >= 0 && Near(samples[t], samples[t + lag]); --t)
                ++matched;
            if (matched * step < Math.Max(MinOverlap, 0.2f * lag * step))
                continue;
            var from = n - lag - matched;
            // a unit standing in a small circle has every period
            if (Extent(samples.AsSpan(from, lag)) < MinExtent)
                continue;
            var laps = 1 + matched / (float)lag;
            var lap = walk.Cut(from * step, Math.Min((from + lag) * step, walk.Length));
            var confidence = laps >= 1.5f ? ExtractionConfidence.High : ExtractionConfidence.Medium;
            var turns = FindTurns(Walk.Create(lap, step).Samples, step);
            // going there and back is a loop with a period too: write it from one end to the other
            if (AsBackAndForth(walk, lag * step) is { } between)
                return (PatrolShape.BackAndForth, confidence, between, $"back and forth, seen {laps:0.0} times");
            return (PatrolShape.Loop, confidence, lap, $"loop, seen {laps:0.0} times" + (turns.Count > 0 ? $", with {turns.Count} turn(s) back" : ""));
        }

        // 2. places where the unit turned and went back the same way
        if (AsBackAndForth(walk, null) is { } ends)
            return (PatrolShape.BackAndForth, ExtractionConfidence.High, ends, "back and forth, both ends seen");
        var turn = FindTurns(samples, step).Where(t => ReachesEnd(t, n, step)).OrderByDescending(t => t.matched).FirstOrDefault();
        if (turn.matched > 0)
        {
            var there = turn.index >= n - 1 - turn.index
                ? walk.Cut(0, turn.index * step)
                : walk.Cut(turn.index * step, walk.Length);
            return (PatrolShape.BackAndForth, ExtractionConfidence.Medium, there, "back and forth, only one end seen - the path can be longer");
        }

        // 3. it came back to where it was first seen
        if (walk.Length >= MinLoopYards && Near(samples[0], samples[^1]))
            return (PatrolShape.Loop, ExtractionConfidence.Medium, walk.Cut(0, walk.Length), "loop, seen once");

        return walk.Length >= MinPartYards
            ? (PatrolShape.Partial, ExtractionConfidence.Low, walk.Cut(0, walk.Length), "only a part was seen: the unit was not seen coming back")
            : null;
    }

    private static bool ReachesEnd((int index, int matched) turn, int n, float step) =>
        turn.matched >= Math.Min(turn.index, n - 1 - turn.index) - (int)MathF.Ceiling(Tolerance / step);

    /// <summary>The way between two turns when the unit does nothing but go between them.</summary>
    private static List<TrackPoint>? AsBackAndForth(Walk walk, float? period)
    {
        var turns = FindTurns(walk.Samples, walk.Step);
        List<TrackPoint>? best = null;
        float bestLength = 0;
        for (int i = 1; i < turns.Count; ++i)
        {
            var length = (turns[i].index - turns[i - 1].index) * walk.Step;
            // the way back was the same as the way there, on both sides or up to the end of the observation
            bool Mirrored((int index, int matched) t) => t.matched * walk.Step >= length - 2 * Tolerance ||
                                                         ReachesEnd(t, walk.Samples.Length, walk.Step);
            if (!Mirrored(turns[i]) || !Mirrored(turns[i - 1]))
                continue;
            if (period.HasValue && Math.Abs(period.Value - 2 * length) > Math.Max(3 * Tolerance, 0.1f * period.Value))
                continue;
            if (length > bestLength)
            {
                best = walk.Cut(turns[i - 1].index * walk.Step, turns[i].index * walk.Step);
                bestLength = length;
            }
        }
        return best;
    }

    /// <summary>Samples around which the walk is mirrored, with the number of mirrored samples on each side.</summary>
    private static List<(int index, int matched)> FindTurns(Vector3[] samples, float step)
    {
        var candidates = new List<(int index, int matched)>();
        int n = samples.Length;
        for (int d = 1; d < n - 1; ++d)
        {
            int k = 0;
            while (d - k - 1 >= 0 && d + k + 1 < n && Near(samples[d - k - 1], samples[d + k + 1]))
                ++k;
            if (k * step < 6)
                continue;
            candidates.Add((d, k));
        }

        var turns = new List<(int index, int matched)>();
        // the samples next to a turn are mirrored for some yards too: the best one of the neighbourhood counts
        foreach (var candidate in candidates.OrderByDescending(c => c.matched))
            if (turns.All(t => Math.Abs(t.index - candidate.index) * step > 2 * Tolerance))
                turns.Add(candidate);
        turns.Sort((a, b) => a.index.CompareTo(b.index));
        return turns;
    }

    private static float Extent(ReadOnlySpan<Vector3> samples)
    {
        var min = samples[0];
        var max = samples[0];
        foreach (var sample in samples)
        {
            min = Vector3.Min(min, sample);
            max = Vector3.Max(max, sample);
        }
        return Vector3.Distance(min, max);
    }

    // ---- joining observations ------------------------------------------------------------------------

    /// <summary>Something to join: what is known about it is kept, every pair needs it.</summary>
    private sealed class Part
    {
        private bool? hasLap;

        public Part(List<TrackPoint> points)
        {
            Points = points;
            Walk = Walk.Create(points, 1);
        }

        public List<TrackPoint> Points { get; }
        public Walk Walk { get; }
        // the search for a lap is slow
        public bool HasLap => hasLap ??= FindLapOnly(Walk);
    }

    /// <summary>Tracks where one begins on the way of another become one walk.</summary>
    private static List<List<TrackPoint>> Join(List<MovementTrack> tracks)
    {
        var parts = tracks.OrderByDescending(t => t.Length).Take(MaxTracks).Select(t => new Part(t.Points)).ToList();
        var different = new HashSet<(Part, Part)>();
        // a closed lap needs nothing more, and joining to it would only add laps
        bool joined = parts.Count > 1;
        while (joined)
        {
            joined = false;
            for (int i = 0; i < parts.Count && !joined; ++i)
            for (int j = 0; j < parts.Count && !joined; ++j)
            {
                if (i == j || different.Contains((parts[i], parts[j])))
                    continue;
                if (TryJoin(parts[i], parts[j]) is not { } result)
                {
                    different.Add((parts[i], parts[j]));
                    continue;
                }
                parts[Math.Min(i, j)] = result;
                parts.RemoveAt(Math.Max(i, j));
                joined = true;
            }
        }
        return parts.Select(p => p.Points).ToList();
    }

    private static Part? TryJoin(Part first, Part second)
    {
        var a = first.Walk;
        var b = second.Walk;
        if (a.Samples.Length > MaxSamples || b.Samples.Length > MaxSamples)
            return null;
        for (int offset = 0; offset < a.Samples.Length - (int)MinOverlap; ++offset)
        {
            int overlap = Math.Min(a.Samples.Length - offset, b.Samples.Length);
            if (overlap < MinOverlap)
                continue;
            int t = 0;
            while (t < overlap && Near(a.Samples[offset + t], b.Samples[t]))
                ++t;
            if (t < overlap)
                continue;
            if (first.HasLap)
                return null;
            if (b.Samples.Length <= a.Samples.Length - offset)
                return first; // the second one is a part of the first one
            var result = a.Cut(0, Math.Max(offset, 0.1f));
            result.RemoveAt(result.Count - 1);
            result.AddRange(second.Points);
            return new Part(result);
        }
        return null;
    }

    private static bool FindLapOnly(Walk walk) => walk.Samples.Length > 2 && FindLap(walk) is { confidence: ExtractionConfidence.High };

    // ---- the points to write --------------------------------------------------------------------------

    private static List<TrackPoint> Finalize(List<TrackPoint> lap, PatrolShape shape, List<Observation> observations)
    {
        // the last point of a loop is the first one again
        if (shape == PatrolShape.Loop && lap.Count > 2 && Vector3.Distance(lap[0].Position, lap[^1].Position) <= Tolerance)
            lap.RemoveAt(lap.Count - 1);

        for (int i = 0; i < lap.Count; ++i)
        {
            bool isStop = lap[i].WaitMs is > 0;
            lap[i] = WithStop(lap[i], observations);
            // one stop, seen from two neighbouring points: it belongs to the one where the unit really stood
            if (i > 0 && lap[i].WaitMs is > 0 && lap[i - 1].WaitMs is > 0 && Vector3.Distance(lap[i].Position, lap[i - 1].Position) <= 3)
            {
                var other = isStop ? i - 1 : i;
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

    public static float DistanceTo(IReadOnlyList<TrackPoint> points, Vector3 position)
    {
        var best = points.Count > 0 ? Vector3.Distance(points[0].Position, position) : float.MaxValue;
        for (int i = 1; i < points.Count; ++i)
            best = Math.Min(best, DistanceToSegment(position, points[i - 1].Position, points[i].Position));
        return best;
    }
}
