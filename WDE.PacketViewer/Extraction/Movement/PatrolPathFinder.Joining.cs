using System;
using System.Collections.Generic;
using System.Linq;

namespace WDE.PacketViewer.Extraction.Movement;

public static partial class PatrolPathFinder
{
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

    private static bool FindLapOnly(Walk walk) => walk.Samples.Length > 2 && FindLap(walk) is { Confidence: ExtractionConfidence.High };
}
