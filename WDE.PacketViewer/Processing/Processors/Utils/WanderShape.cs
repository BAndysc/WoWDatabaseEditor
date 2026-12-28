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
        var area = Vector2.Distance(min, max);
        return area <= MaxArea && area < walked * MaxAreaPart;

        static Vector2 ToVector(Vec3 v) => new(v.X, v.Y);
    }
}
