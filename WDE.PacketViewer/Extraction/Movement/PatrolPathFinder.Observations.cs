using System;
using System.Collections.Generic;
using WDE.PacketViewer.Processing.Processors;
using WowPacketParser.Proto;

namespace WDE.PacketViewer.Extraction.Movement;

public static partial class PatrolPathFinder
{
    /// <summary>Of a cyclic path.</summary>
    private const int FewestCorners = 3;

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
            if (path.Segments.Count == 1 && (path.Segments[0].Flags & UniversalSplineFlag.Cyclic) != 0 && path.Segments[0].Waypoints.Count >= FewestCorners)
            {
                Finish();
                var cyclic = new MovementTrack { IsCyclic = true, FirstPacket = path.FirstPacketNumber, MoveSeconds = path.TotalMoveTime / (float)Amounts.MsPerSecond };
                foreach (var waypoint in path.Segments[0].Waypoints)
                    AddPoint(cyclic, ToVector(waypoint));
                // it ends where it begins
                if (cyclic.Points.Count > FewestCorners && Vector3.DistanceSquared(cyclic.Points[^1].Position, cyclic.Points[0].Position) < 0.01f)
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
                {
                    track.Points[^1] = track.Points[^1] with { WaitMs = wait <= MaxWaitMs ? (uint)wait : null };
                    if (wait <= MaxWaitMs)
                        track.Stops.Add(new TrackStop(track.Points[^1].Position, lastEnd.Value, path.PathStartTime, path.FirstPacketNumber));
                }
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
                track.MoveSeconds += segment.MoveTime / (float)Amounts.MsPerSecond;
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
}
