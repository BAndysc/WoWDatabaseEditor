using System.Collections.Generic;

namespace WDE.PacketViewer.Extraction.Movement;

/// <summary>A place a unit passed. <see cref="WaitMs"/> = how long it stood there, null when it is not known (the
/// observation ended there).</summary>
public readonly record struct TrackPoint(Vector3 Position, uint? WaitMs = 0, float? Orientation = null);

/// <summary>One uninterrupted observation of a moving unit.</summary>
public sealed class MovementTrack
{
    public List<TrackPoint> Points { get; } = new();
    /// <summary>The server sent the whole path as one cyclic spline: the points are exactly one lap.</summary>
    public bool IsCyclic { get; init; }
    public int FirstPacket { get; init; }
    public float MoveSeconds { get; set; }
    public float Length => PatrolPathFinder.LengthOf(Points);
}

public enum PatrolShape
{
    Loop,
    BackAndForth,
    /// <summary>Only a part of the path was seen, it does not close.</summary>
    Partial
}

public enum ExtractionConfidence
{
    Low,
    Medium,
    High
}

public sealed class PatrolPath
{
    public required PatrolShape Shape { get; init; }
    public required ExtractionConfidence Confidence { get; init; }
    /// <summary>One lap. After the last point the unit goes to the first one.</summary>
    public required List<TrackPoint> Points { get; init; }
    public required string Reason { get; init; }
    public float Length { get; init; }
    /// <summary>Yards per second while moving, 0 = unknown.</summary>
    public float Speed { get; init; }
}
