using System;
using System.Collections.Generic;
using System.Numerics;
using WDE.PacketViewer.Utils;
using WowPacketParser.Proto;

namespace WDE.PacketViewer.Processing.Processors.Utils
{
    /// <summary>A unit was stopped on its way.</summary>
    /// <param name="Position">where</param>
    /// <param name="Done">the part of the time of the spline which was over</param>
    /// <param name="Time">when</param>
    public readonly record struct SplineStop(Vec3 Position, double Done, DateTime Time);

    /// <summary>A unit which gets another order, or stops, does not go to the end of its spline.</summary>
    public static class InterruptedSpline
    {
        /// <summary>The place which the server tells is on the way, as far as the client knows it.</summary>
        private const float OnTheWay = 1.5f;

        /// <summary>Replaces what is behind the place where the unit is by that place.</summary>
        /// <param name="start">where the spline began</param>
        /// <param name="points">of the spline</param>
        /// <param name="at">where the unit is</param>
        /// <param name="done">the part of the time which is over: the way can come to the same place several times</param>
        /// <returns>false = it is at the end</returns>
        public static bool Cut(Vec3 start, List<Vec3> points, Vec3 at, double done)
        {
            var estimated = start.TotalDistance(points) * done;
            int byTime = -1, byPlace = -1;
            double length = 0, closest = double.MaxValue;
            var before = start;
            for (int i = 0; i < points.Count; ++i)
            {
                var next = points[i];
                double step = before.Distance2D(next);
                if (byTime == -1 && length + step > estimated)
                    byTime = i;
                var along = Along(before, next, at);
                if (Vector2.Distance(Vector2.Lerp(Flat(before), Flat(next), along), Flat(at)) <= OnTheWay && Math.Abs(length + along * step - estimated) is var off && off < closest)
                    (byPlace, closest) = (i, off);
                length += step;
                before = next;
            }
            if (byTime == -1)
                return false;
            var from = byPlace != -1 ? byPlace : byTime;
            points.RemoveRange(from, points.Count - from);
            points.Add(at);
            return true;
        }

        /// <returns>0 = the closest place of the line is its start, 1 = its end</returns>
        private static float Along(Vec3 from, Vec3 to, Vec3 at)
        {
            var way = Flat(to) - Flat(from);
            return way.LengthSquared() > 0 ? Math.Clamp(Vector2.Dot(Flat(at) - Flat(from), way) / way.LengthSquared(), 0, 1) : 0;
        }

        private static Vector2 Flat(Vec3 v) => new(v.X, v.Y);
    }
}
