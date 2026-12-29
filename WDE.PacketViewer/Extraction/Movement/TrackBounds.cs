using System.Collections.Generic;

namespace WDE.PacketViewer.Extraction.Movement;

/// <summary>The box around a track: tells without a look at each point that a place is far away from all of them.</summary>
public readonly record struct TrackBounds(Vector3 Min, Vector3 Max)
{
    /// <summary>Yards, for the rounding of floats.</summary>
    private const float Tolerance = 0.1f;

    public static TrackBounds Of(IReadOnlyList<TrackPoint> points)
    {
        var (min, max) = (new Vector3(float.MaxValue), new Vector3(float.MinValue));
        for (int i = 0; i < points.Count; ++i)
        {
            min = Vector3.Min(min, points[i].Position);
            max = Vector3.Max(max, points[i].Position);
        }
        return new TrackBounds(min, max);
    }

    /// <summary>From one corner to the other on the ground, in yards.</summary>
    public float Width => Min.X <= Max.X ? Vector2.Distance(new Vector2(Min.X, Min.Y), new Vector2(Max.X, Max.Y)) : 0;

    /// <summary>Whether a point of the track can be this close: false is certain, true is not.</summary>
    public bool CanBeWithin(float distance, Vector3 position) =>
        Min.X <= Max.X && Vector3.DistanceSquared(position, Vector3.Clamp(position, Min, Max)) <= (distance + Tolerance) * (distance + Tolerance);

    /// <summary>Whether a point of the track can be this close to one of another track: false is certain, true is not.</summary>
    public bool CanBeWithin(float distance, in TrackBounds other) =>
        Min.X <= Max.X && other.Min.X <= other.Max.X && CanBeWithin(distance, Vector3.Clamp(Vector3.Clamp(other.Min, Min, Max), other.Min, other.Max));
}
