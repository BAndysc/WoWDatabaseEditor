using System;
using System.Collections.Generic;
using WDE.PacketViewer.Processing.Processors;

namespace WDE.PacketViewer.Extraction.Movement;

/// <summary>Where a unit was at any time while it was seen walking.</summary>
public sealed class WalkTimeline
{
    /// <summary>One straight line, or a stop when both ends are the same.</summary>
    private readonly record struct Leg(double From, double To, Vector3 Start, Vector3 End)
    {
        public bool IsWalk => Start != End;
        public Vector3 At(double time) => Vector3.Lerp(Start, End, To <= From ? 1 : (float)Math.Clamp((time - From) / (To - From), 0, 1));
    }

    /// <param name="Seconds">in the clock of the sniff</param>
    /// <param name="Position">of the unit</param>
    /// <param name="Heading">in radians</param>
    public readonly record struct Sample(double Seconds, Vector3 Position, float Heading);

    private const double SampleSeconds = 1;
    /// <summary>In yards: a shorter way tells no heading.</summary>
    private const float LeastWay = 0.5f;

    private readonly List<Leg> legs = [];

    public bool IsEmpty => legs.Count == 0;
    public double From => legs[0].From;
    public double To => legs[^1].To;
    public TrackBounds Bounds { get; }

    /// <param name="state">what the sniff tells of the unit</param>
    public WalkTimeline(IWaypointProcessor.UnitMovementState state)
    {
        foreach (var path in state.Paths)
        {
            var time = (path.PathStartTime - DateTime.UnixEpoch).TotalSeconds;
            foreach (var segment in path.Segments)
            {
                time = segment.StartTime is { } start ? (start - DateTime.UnixEpoch).TotalSeconds : time + (segment.Wait?.TotalSeconds ?? 0);
                Add(segment, time);
                time += segment.MoveTime / (double)Amounts.MsPerSecond;
            }
        }
        List<TrackPoint> places = legs.Count == 0 ? [] : [new TrackPoint(legs[0].Start)];
        foreach (var leg in legs)
            places.Add(new TrackPoint(leg.End));
        Bounds = TrackBounds.Of(places);
    }

    private void Add(IWaypointProcessor.Segment segment, double time)
    {
        var length = segment.FinalLength();
        if (length <= 0 || segment.MoveTime == 0)
            return;
        var from = PatrolPathFinder.ToVector(segment.InitialNpcPosition);
        if (legs.Count > 0)
        {
            var last = legs[^1];
            if (last.To > time)
                // the next move comes before the end of this one
                legs[^1] = last with { To = Math.Max(last.From, time), End = from };
            else if (last.To < time && Vector3.Distance(last.End, from) <= PatrolPathFinder.MaxGap)
                legs.Add(new Leg(last.To, time, last.End, last.End));
        }
        var secondsPerYard = segment.MoveTime / (double)Amounts.MsPerSecond / length;
        foreach (var waypoint in segment.Waypoints)
        {
            var to = PatrolPathFinder.ToVector(waypoint);
            var end = time + Vector3.Distance(from, to) * secondsPerYard;
            if (to != from)
                legs.Add(new Leg(time, end, from, to));
            (time, from) = (end, to);
        }
    }

    /// <returns>null = it is not known where the unit was</returns>
    public Vector3? PositionAt(double time)
    {
        int low = 0, high = legs.Count - 1;
        while (low <= high)
        {
            var middle = (low + high) / 2;
            var leg = legs[middle];
            if (time < leg.From)
                high = middle - 1;
            else if (time > leg.To)
                low = middle + 1;
            else
                return leg.At(time);
        }
        return null;
    }

    /// <summary>Tells where it was each second while it walked.</summary>
    /// <param name="output">gets the samples</param>
    /// <param name="turnSeconds">the heading is where it went in this time, so it turns slowly at a corner</param>
    public void SampleWalks(List<Sample> output, double turnSeconds)
    {
        output.Clear();
        double next = double.MinValue;
        foreach (var leg in legs)
        {
            if (!leg.IsWalk)
                continue;
            for (var time = Math.Max(leg.From, next); time <= leg.To; time = next)
            {
                var position = leg.At(time);
                var way = position - (PositionAt(time - turnSeconds) ?? position);
                if (way.X * way.X + way.Y * way.Y < LeastWay * LeastWay)
                    way = leg.End - leg.Start;
                output.Add(new Sample(time, position, MathF.Atan2(way.Y, way.X)));
                next = time + SampleSeconds;
            }
        }
    }
}
