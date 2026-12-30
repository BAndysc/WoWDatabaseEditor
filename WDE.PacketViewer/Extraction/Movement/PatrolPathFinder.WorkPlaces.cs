using System;
using System.Collections.Generic;

namespace WDE.PacketViewer.Extraction.Movement;

/// <summary>A round of a few yards, for example between the anvil and the furnace of a smith: too short to be told from its shape.</summary>
public static partial class PatrolPathFinder
{
    /// <summary>In yards: only the numbers are rounded.</summary>
    private const float SameStop = 0.1f;
    /// <summary>With more stops it goes far enough to be told from its shape.</summary>
    private const int MostStops = 6;

    /// <summary>The unit looks into a certain direction at each of its stops, and comes to the first one again.</summary>
    /// <param name="tracks">of the unit</param>
    /// <returns>null = no such round was seen as a whole</returns>
    private static FoundLap? FindRoundOfStops(List<MovementTrack> tracks)
    {
        foreach (var track in tracks)
        {
            var points = track.Points;
            for (int first = 0; first < points.Count; ++first)
            {
                var start = points[first];
                var again = points.FindIndex(first + 1, p => IsSameStop(p, start));
                if (again < 0)
                    continue;
                var lap = points.GetRange(first, again - first);
                // (nobody saw how it came to the place where it was first seen)
                lap[0] = start with { Orientation = points[again].Orientation };
                var stops = lap.FindAll(p => p.Orientation != null).Count;
                if (stops is < 2 or > MostStops)
                    continue;
                return new FoundLap(PatrolShape.Loop, ExtractionConfidence.Medium, lap, $"it comes back to its {stops} stops, and looks into the same direction there each time");
            }
        }
        return null;
    }

    private static bool IsSameStop(TrackPoint again, TrackPoint first) => again.Orientation is { } facing && Vector3.Distance(again.Position, first.Position) <= SameStop &&
        (first.Orientation is not { } before || MathF.Abs(MathF.IEEERemainder(facing - before, MathF.Tau)) < SameFacing);
}
