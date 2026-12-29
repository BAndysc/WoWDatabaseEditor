using System;
using System.Collections.Generic;

namespace WDE.PacketViewer.Extraction.Movement;

public static partial class PatrolPathFinder
{
    /// <summary>The whole ways between two ends, of units which were seen turning at one end first and at the other one at another time.</summary>
    /// <param name="halves">the ways with one end, which is their first point</param>
    private static IEnumerable<FoundLap> JoinHalves(IReadOnlyList<List<TrackPoint>> halves)
    {
        for (int i = 0; i < halves.Count; ++i)
            for (int j = i + 1; j < halves.Count; ++j)
                if (JoinHalves(halves[i], halves[j]) is { } whole)
                    yield return new FoundLap(PatrolShape.BackAndForth, ExtractionConfidence.High, whole, "back and forth, the ends were seen at different times");
    }

    /// <returns>null = they don't go along each other for long enough</returns>
    private static List<TrackPoint>? JoinHalves(List<TrackPoint> first, List<TrackPoint> second)
    {
        List<TrackPoint> toEnd = [.. second];
        toEnd.Reverse();
        var from = Walk.Create(first, Math.Max(1, LengthOf(first) / MaxSamples));
        var meeting = -1;
        for (int i = 0; i < from.Samples.Length; ++i)
            if (Near(from.Samples[i], toEnd[0].Position) && (meeting < 0 || Vector3.DistanceSquared(from.Samples[i], toEnd[0].Position) < Vector3.DistanceSquared(from.Samples[meeting], toEnd[0].Position)))
                meeting = i;
        if (meeting < 0 || (from.Samples.Length - 1 - meeting) * from.Step < MinOverlap)
            return null;
        // from there on both are the same way
        var way = new PathProximity(toEnd, Tolerance);
        for (int i = meeting; i < from.Samples.Length; ++i)
            if (!way.Contains(from.Samples[i]))
                return null;
        // the end of the first one is no place where the second one walks on
        if (way.Contains(from.Samples[0]))
            return null;
        var whole = from.Cut(0, meeting * from.Step);
        whole.RemoveAt(whole.Count - 1);
        whole.AddRange(toEnd);
        return whole;
    }
}
