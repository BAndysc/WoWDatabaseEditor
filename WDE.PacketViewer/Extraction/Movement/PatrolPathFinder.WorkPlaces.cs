using System;
using System.Collections.Generic;
using System.Linq;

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
                if (stops is >= 2 and <= MostStops)
                    return new FoundLap(PatrolShape.Loop, ExtractionConfidence.Medium, lap, $"it comes back to its {stops} stops, and looks into the same direction there each time");
                if (stops == 1 && lap.Count is >= FewestPlaces and <= MostStops && CountRepeatedLegs(tracks, lap) is >= EnoughLegs and var legs)
                    return new FoundLap(PatrolShape.Loop, ExtractionConfidence.Medium, lap, $"it comes back to its {lap.Count} places, and {legs} times more it went from one of them to the same next one");
            }
        }
        return null;
    }

    /// <summary>The places are only a few yards from each other, so just the exact one tells how long the unit stands there.</summary>
    private static List<TrackPoint> WithOwnStops(List<TrackPoint> lap, List<MovementTrack> tracks) => lap.ConvertAll(place =>
    {
        List<TrackPoint> there = [.. tracks.SelectMany(t => t.Points).Where(p => IsSamePlace(p, place))];
        List<uint> waits = [.. there.Where(p => p.WaitMs is > 0).Select(p => p.WaitMs!.Value).Order()];
        var atLeast = there.Max(p => p.AtLeastMs);
        var facing = there.Find(p => p.Orientation != null).Orientation;
        // (it stood there until it was out of sight)
        return waits.Count > 0 ? new TrackPoint(place.Position, waits[waits.Count / 2], facing)
            : atLeast >= LeastStayMs ? new TrackPoint(place.Position, atLeast, facing) { AtLeastMs = atLeast }
            : new TrackPoint(place.Position, 0, facing);
    });

    /// <summary>With two places every way leads to the other one.</summary>
    private const int FewestPlaces = 3;
    /// <summary>Fewer can be chance.</summary>
    private const int EnoughLegs = 3;

    /// <summary>How many times it was seen going from a place of the round to the next one, without the round itself.</summary>
    /// <returns>0 = once it went somewhere else, so there is no round</returns>
    private static int CountRepeatedLegs(List<MovementTrack> tracks, List<TrackPoint> lap)
    {
        var legs = 0;
        foreach (var track in tracks)
            for (int i = 1; i < track.Points.Count; ++i)
                if (lap.FindIndex(p => IsSamePlace(p, track.Points[i - 1])) is >= 0 and var from)
                {
                    if (!IsSamePlace(lap[(from + 1) % lap.Count], track.Points[i]))
                        return 0;
                    legs++;
                }
        return legs - lap.Count;
    }

    private static bool IsSamePlace(TrackPoint a, TrackPoint b) => Vector3.Distance(a.Position, b.Position) <= SameStop;

    private static bool IsSameStop(TrackPoint again, TrackPoint first) => again.Orientation is { } facing && Vector3.Distance(again.Position, first.Position) <= SameStop &&
        (first.Orientation is not { } before || MathF.Abs(MathF.IEEERemainder(facing - before, MathF.Tau)) < SameFacing);
}
