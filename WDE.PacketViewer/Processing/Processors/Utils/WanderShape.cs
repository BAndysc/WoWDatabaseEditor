using System;
using System.Collections.Generic;
using System.Numerics;
using WowPacketParser.Proto;

namespace WDE.PacketViewer.Processing.Processors;

/// <summary>Tells random movement by where a unit gets, not by how it turns: who wanders walks many yards and stays around its home,
/// who follows a path gets further away with each move.</summary>
public static class WanderShape
{
    /// <summary>With fewer moves nobody got anywhere yet.</summary>
    private const int MinMoves = 4;
    /// <summary>The diagonal of the area, in yards: servers let creatures wander 30 yards from their home at most.</summary>
    private const float MaxArea = 75;
    /// <summary>The part of the walked yards which the area can have.</summary>
    private const float MaxAreaPart = 0.3f;

    public static bool StaysAround(IReadOnlyList<IWaypointProcessor.Path> paths)
    {
        if (paths.Count < MinMoves || paths[0].Segments is not [var first, ..])
            return false;
        var min = ToVector(first.InitialNpcPosition);
        var max = min;
        float walked = 0;
        foreach (var path in paths)
        {
            foreach (var segment in path.Segments)
                walked += segment.FinalLength();
            // only the ends: on the way there can be an obstacle to walk around
            if (path.Segments is not [.., { Waypoints: [.., var last] }])
                continue;
            var end = ToVector(last);
            min = Vector2.Min(min, end);
            max = Vector2.Max(max, end);
        }
        return IsSmall(Vector2.Distance(min, max), walked);
    }

    /// <summary>With fewer places to go to a path can have so many points.</summary>
    private const int MinDestinations = 8;
    /// <summary>The part of the destinations which can be the same by chance.</summary>
    private const float MaxRepeated = 0.1f;
    private const float SamePlaceYards = 0.5f;

    /// <summary>It goes criss-cross through a small area, and each time to a new place: on a path it would come to the same points again.</summary>
    public static bool NeverReturns(IReadOnlyList<IWaypointProcessor.Path> paths)
    {
        var places = new List<Vector2>();
        int repeated = 0;
        float walked = 0;
        foreach (var path in paths)
            foreach (var segment in path.Segments)
            {
                walked += segment.FinalLength();
                if (segment.Destination is not { } destination)
                    continue;
                var place = ToVector(destination);
                // (the same move is sent again when the unit goes on after a stop)
                if (places.Count > 0 && IsSame(places[^1], place))
                    continue;
                if (places.Exists(p => IsSame(p, place)))
                    repeated++;
                places.Add(place);
            }
        if (places.Count < MinDestinations || repeated > places.Count * MaxRepeated)
            return false;
        var (min, max) = (places[0], places[0]);
        foreach (var place in places)
            (min, max) = (Vector2.Min(min, place), Vector2.Max(max, place));
        return IsSmall(Vector2.Distance(min, max), walked);

        static bool IsSame(Vector2 a, Vector2 b) => Vector2.DistanceSquared(a, b) < SamePlaceYards * SamePlaceYards;
    }

    private static bool IsSmall(float area, float walked) => area <= MaxArea && area < walked * MaxAreaPart;

    private static Vector2 ToVector(Vec3 v) => new(v.X, v.Y);
}
