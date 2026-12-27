using System;
using System.Collections.Generic;
using System.Linq;
using WDE.PacketViewer.Extraction.Verification;
using WDE.PacketViewer.Mcp.SniffEvents;

namespace WDE.PacketViewer.Extraction.Drafts;

/// <summary>A move which goes around: a script which only knows its end would take the straight way.</summary>
/// <param name="From">where the move starts</param>
/// <param name="Points">where it goes through, with the end</param>
/// <param name="Deviation">how far the way is from the straight line, in yards</param>
/// <param name="Speed">yards in a second, 0 = the sniff doesn't tell</param>
/// <param name="IsSmooth">it flies or goes in a curve</param>
public sealed record SceneRoute(ScenePosition From, IReadOnlyList<ScenePosition> Points, float Deviation, float Speed, bool IsSmooth)
{
    /// <summary>On the ground the server finds the way around obstacles itself.</summary>
    private const float MinDeviation = 10, MinSmoothDeviation = 3;
    /// <summary>A point so close to the way without it is left out.</summary>
    private const float SamePlaceYards = 0.5f;

    /// <returns>null = it goes straight, or nearly so</returns>
    public static SceneRoute? Of(SniffEvent move)
    {
        if (move.Points is not { Count: > 1 } points || ScenePosition.Of(move.From) is not { } from)
            return null;
        var way = points.Select(p => new ScenePosition(p[0], p[1], p[2])).ToList();
        var deviation = way.Max(p => p.DistanceTo(from, way[^1]));
        return deviation < (move.Smooth == true ? MinSmoothDeviation : MinDeviation) ? null : new SceneRoute(from, Simplify(from, way), deviation, SpeedOf(move), move.Smooth == true);
    }

    /// <summary>In yards per second, 0 = the sniff doesn't tell.</summary>
    public static float SpeedOf(SniffEvent move)
    {
        if (move.Points is not { Count: > 0 } points || move.DurationMs is not > 0)
            return 0;
        var last = ScenePosition.Of(move.From ?? points[0])!.Value;
        float length = 0;
        foreach (var point in points)
        {
            var next = new ScenePosition(point[0], point[1], point[2]);
            length += last.DistanceTo(next);
            last = next;
        }
        return length / (move.DurationMs.Value / 1000f);
    }

    /// <summary>The farthest place of the points from the route.</summary>
    public float DistanceFrom(IReadOnlyList<ScenePosition> route) => Points.Max(point => DistanceTo(point, route));

    public static float DistanceTo(ScenePosition point, IReadOnlyList<ScenePosition> route)
    {
        var closest = route.Count == 1 ? point.DistanceTo(route[0]) : float.MaxValue;
        for (int i = 1; i < route.Count; ++i)
            closest = Math.Min(closest, point.DistanceTo(route[i - 1], route[i]));
        return closest;
    }

    /// <summary>Without the points on the straight lines between the others.</summary>
    private static List<ScenePosition> Simplify(ScenePosition from, IReadOnlyList<ScenePosition> way)
    {
        var result = new List<ScenePosition>();
        var parts = new Stack<(int First, int Last)>();
        ScenePosition At(int index) => index < 0 ? from : way[index];
        parts.Push((-1, way.Count - 1));
        while (parts.TryPop(out var part))
        {
            var (farthest, distance) = (-1, SamePlaceYards);
            for (int i = part.First + 1; i < part.Last; ++i)
                if (way[i].DistanceTo(At(part.First), At(part.Last)) is var away && away > distance)
                    (farthest, distance) = (i, away);
            if (farthest == -1)
                result.Add(way[part.Last]);
            else
            {
                parts.Push((farthest, part.Last));
                parts.Push((part.First, farthest));
            }
        }
        return result;
    }
}
