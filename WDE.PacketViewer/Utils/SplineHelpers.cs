using System;
using WowPacketParser.Proto;

namespace WDE.PacketViewer.Utils;

/// <summary>The way of a unit which comes into sight while it moves has one more place at each end, nobody goes there: they only bend the curve.</summary>
public static class SplineHelpers
{
    private const int FewestPlaces = 4;
    /// <summary>In yards.</summary>
    private const float SamePlace = 0.05f;

    public static ReadOnlySpan<Vec3> WithoutHelpers(ReadOnlySpan<Vec3> points, UniversalSplineFlag flags) =>
        points.Length >= FewestPlaces && ((flags & UniversalSplineFlag.CatmullRom) != 0 || HasHelpers(points)) ? points[1..^1] : points;

    /// <summary>Since Legion straight ways have them, too, and no flag tells it: the first place mirrors the third one, the last one is there twice.</summary>
    private static bool HasHelpers(ReadOnlySpan<Vec3> points)
    {
        var (first, start, next) = (points[0], points[1], points[2]);
        var mirrored = new Vec3 { X = 2 * start.X - next.X, Y = 2 * start.Y - next.Y, Z = 2 * start.Z - next.Z };
        return first.Distance3D(mirrored) <= SamePlace && points[^1].Distance3D(points[^2]) <= SamePlace;
    }
}
