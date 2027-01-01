using System;
using System.Collections.Generic;
using WDE.PacketViewer.Processing.Processors;
using WowPacketParser.Proto;

namespace WDE.PacketViewer.Extraction.Movement;

public static partial class PatrolPathFinder
{
    /// <summary>Of a cyclic path.</summary>
    private const int FewestCorners = 3;

    /// <summary>The movement of a unit in parts between which it can have been anywhere.</summary>
    public static List<MovementTrack> Split(IWaypointProcessor.UnitMovementState state)
    {
        var splitter = new TrackSplitter();
        foreach (var path in state.Paths)
            if (path.Segments.Count > 0)
                splitter.Add(path);
        return splitter.Finish();
    }

    private sealed class TrackSplitter
    {
        private readonly List<MovementTrack> tracks = new();
        private MovementTrack? track;
        /// <summary>When the last movement was over.</summary>
        private DateTime? lastEnd;

        public List<MovementTrack> Finish()
        {
            if (track is { Points.Count: >= 2 })
            {
                track.Points[^1] = track.Points[^1] with { WaitMs = null };
                track.StandsSince = lastEnd;
                tracks.Add(track);
            }
            track = null;
            return tracks;
        }

        public void Add(IWaypointProcessor.Path path)
        {
            if (path.Segments is [{ Waypoints.Count: >= FewestCorners } whole] && (whole.Flags & UniversalSplineFlag.Cyclic) != 0)
            {
                Finish();
                tracks.Add(CyclicTrack(path, whole));
                return;
            }

            // it runs after somebody
            if (path.Segments.Exists(s => s.FinalTarget != null))
            {
                Finish();
                lastEnd = null;
                return;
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
            else if (IsTurn(path, start) && track.Points.Count > 1)
            {
                // (it still stands there)
                if (path.Segments[^1].FinalOrientation is { } facing)
                    track.Points[^1] = track.Points[^1] with { Orientation = facing };
                return;
            }
            else if (lastEnd is { } standsSince)
                AddWait(track, standsSince, path.PathStartTime, path.FirstPacketNumber);

            foreach (var segment in path.Segments)
            {
                if (segment.JumpGravity.HasValue || (segment.Flags & UniversalSplineFlag.Falling) != 0)
                {
                    // a jump is a script, not a patrol, and what flew falls when it dies
                    lastEnd = null;
                    Finish();
                    break;
                }
                // (it only paused on its way)
                if (segment is { Wait: { } wait, StartTime: { } goesOn } && track.Points.Count > 0)
                    AddWait(track, goesOn - wait, goesOn, segment.PacketNumber);
                AddSegment(track, segment);
            }
            lastEnd = path.EndTime;
        }

        private static bool IsTurn(IWaypointProcessor.Path path, Vector3 start) =>
            path.Segments.TrueForAll(s => !s.JumpGravity.HasValue && (s.Flags & UniversalSplineFlag.Falling) == 0 && s.Waypoints.TrueForAll(w => IsSamePlace(ToVector(w), start)));

        /// <param name="track">ends where it waits</param>
        /// <param name="since">when it came there</param>
        /// <param name="until">when it went on</param>
        /// <param name="packet">which tells that it goes on</param>
        private static void AddWait(MovementTrack track, DateTime since, DateTime until, int packet)
        {
            var wait = (until - since).TotalMilliseconds;
            if (wait < MinWaitMs)
                return;
            var isPartOfPath = wait <= MaxWaitMs;
            track.Points[^1] = track.Points[^1] with { WaitMs = isPartOfPath ? (uint)wait : null };
            if (isPartOfPath)
                track.Stops.Add(new TrackStop(track.Points[^1].Position, since, until, packet));
        }

        private static void AddSegment(MovementTrack track, IWaypointProcessor.Segment segment)
        {
            foreach (var waypoint in segment.Waypoints)
                AddPoint(track, ToVector(waypoint));
            if (segment.FinalOrientation.HasValue && track.Points.Count > 0)
                track.Points[^1] = track.Points[^1] with { Orientation = segment.FinalOrientation };
            track.MoveSeconds += segment.MoveTime / (float)Amounts.MsPerSecond;
            if ((segment.Flags & UniversalSplineFlag.CatmullRom) != 0)
                track.Curves++;
            else
                track.Lines++;
        }

        private static MovementTrack CyclicTrack(IWaypointProcessor.Path path, IWaypointProcessor.Segment whole)
        {
            var cyclic = new MovementTrack
            {
                IsCyclic = true, Flies = (whole.Flags & UniversalSplineFlag.Flying) != 0,
                FirstPacket = path.FirstPacketNumber, MoveSeconds = path.TotalMoveTime / (float)Amounts.MsPerSecond
            };
            foreach (var waypoint in whole.Waypoints)
                AddPoint(cyclic, ToVector(waypoint));
            // it ends where it begins, and what comes before that is the way to it
            var begin = cyclic.Points.FindIndex(p => IsSamePlace(p.Position, cyclic.Points[^1].Position));
            if (cyclic.Points.Count - 1 - begin >= FewestCorners)
            {
                cyclic.Points.RemoveAt(cyclic.Points.Count - 1);
                cyclic.Points.RemoveRange(0, begin);
            }
            return cyclic;
        }
    }

    private const float SamePlaceYards = 0.1f;

    private static bool IsSamePlace(Vector3 a, Vector3 b) => Vector3.DistanceSquared(a, b) < SamePlaceYards * SamePlaceYards;

    private static void AddPoint(MovementTrack track, Vector3 position)
    {
        if (track.Points.Count > 0 && IsSamePlace(track.Points[^1].Position, position))
            return;
        track.Points.Add(new TrackPoint(position));
    }

    internal static Vector3 ToVector(Vec3 v) => new(v.X, v.Y, v.Z);

    public static float LengthOf(IReadOnlyList<TrackPoint> points)
    {
        float length = 0;
        for (int i = 1; i < points.Count; ++i)
            length += Vector3.Distance(points[i - 1].Position, points[i].Position);
        return length;
    }

    private sealed class Walk
    {
        /// <summary>So many samples the found turn can be beside the real one.</summary>
        private const int TurnSamples = 2;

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

        /// <summary>The samples are equally far from each other, so the one of a turn is only near the point where the unit really turned.</summary>
        /// <param name="sample">the index of it</param>
        /// <returns>how far the unit walked until it turned</returns>
        public float DistanceOfTurn(int sample)
        {
            var seen = sample * Step;
            float? turn = null;
            for (int i = 1; i < Points.Count - 1; ++i)
                if (Math.Abs(Distances[i] - seen) <= Math.Abs((turn ?? seen + TurnSamples * Step) - seen) && IsTurn(i))
                    turn = Distances[i];
            return turn ?? seen;
        }

        private bool IsTurn(int i) => Vector3.Dot(Points[i].Position - Points[i - 1].Position, Points[i + 1].Position - Points[i].Position) < 0;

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
}
