using System;
using System.Collections.Generic;
using System.Linq;
using WDE.QueryGenerators.Models;

namespace WDE.PacketViewer.Extraction.Movement;

/// <summary>Where a creature with random movement went.</summary>
public readonly record struct WanderArea(Vector3 Home, float Distance)
{
    /// <summary>With fewer moves it is not known whether they are random.</summary>
    public const int MinMoves = 4;
    /// <summary>The points further away than that part of them can be a chase.</summary>
    private const float UsualPart = 0.95f;
    /// <summary>Servers choose the distance evenly: the furthest place is about twice as far as the middle one, with few places a bit
    /// more. Beyond that something called the creature away.</summary>
    private const float OutsideFactor = 4;
    private const float MinDistance = 1;
    private const float MaxDistance = 30;

    /// <summary>null = the units did not wander. Nobody knows the home of a creature without a spawn: it is the point
    /// closest to the middle, because the middle itself can be in the ground.</summary>
    public static WanderArea? Of(IReadOnlyList<SniffedObject> units)
    {
        if (units.Sum(u => u.Moves) < MinMoves || units.Any(u => u.Moves > 0 && u.RandomRatio <= Extractors.PatrolExtractor.RandomMovementRatio))
            return null;
        var points = WithoutOutside(Points(units));
        if (points.Count == 0)
            return null;
        var middle = new Vector3(points.Average(p => p.X), points.Average(p => p.Y), points.Average(p => p.Z));
        var home = points.MinBy(p => Vector3.Distance(p, middle));
        return new WanderArea(home, DistanceFrom(home, points));
    }

    private static float DistanceFrom(Vector3 home, List<Vector3> points)
    {
        var distances = points.Select(p => Vector3.Distance(p, home)).Order().ToList();
        return Math.Clamp(MathF.Ceiling(distances[(int)((distances.Count - 1) * UsualPart)]), MinDistance, MaxDistance);
    }

    private static List<Vector3> WithoutOutside(List<Vector3> points)
    {
        if (points.Count == 0)
            return points;
        var middle = new Vector3(Median(points.Select(p => p.X)), Median(points.Select(p => p.Y)), Median(points.Select(p => p.Z)));
        var limit = Math.Max(Median(points.Select(p => Vector3.Distance(p, middle))), MinDistance) * OutsideFactor;
        return points.Where(p => Vector3.Distance(p, middle) <= limit).ToList();
    }

    private static float Median(IEnumerable<float> values)
    {
        var sorted = values.Order().ToList();
        return sorted[sorted.Count / 2];
    }

    private static List<Vector3> Points(IReadOnlyList<SniffedObject> units) =>
        units.SelectMany(u => u.Tracks).SelectMany(t => t.Points).Select(p => p.Position).ToList();
}
