using Prism.Events;
using TheMaths;
using WDE.Common.Database;

namespace WDE.MapSpawns.Models.Waypoints;

/// <summary>
/// An externally-sourced path (e.g. sniffed npc movement) to bring into the waypoint editor as a
/// regular editable path. Enqueued from any thread via
/// <see cref="IWaypointEditorService.RequestImportPath"/>; the waypoint module executes it on the
/// engine thread (which owns the editor state).
/// </summary>
public sealed class WaypointImportRequest
{
    /// <summary>Points in order. Delay/Orientation may be prefilled; PathId/PointId are reassigned.</summary>
    public required List<UniversalWaypoint> Points { get; init; }

    /// <summary>When non-zero, the path is attached to the nearest loaded creature spawn with this
    /// entry around <see cref="AttachHint"/> (if the core supports creature paths). No match or 0 =
    /// a standalone path with a freshly allocated id.</summary>
    public uint AttachEntry { get; init; }

    /// <summary>Where to look for the attach target - usually the path's first point.</summary>
    public Vector3 AttachHint { get; init; }

    /// <summary>When set, the path is for exactly this creature spawn of <see cref="Map"/>, and the import waits until the
    /// map is loaded. The creature gets the path when it is saved, not before.</summary>
    public uint AttachGuid { get; init; }
    public int Map { get; init; }

    /// <summary>With <see cref="AttachGuid"/>: the path belongs to the entry of the creature, not to the spawn.</summary>
    public bool OfEntry { get; init; }

    /// <summary>With <see cref="AttachGuid"/>: how the creature walks the path.</summary>
    public MovementType Movement { get; init; } = MovementType.Waypoint;

    /// <summary>The creature goes through all points without a stop, for cores which have a flag of the path for it.</summary>
    public bool IsOneSpline { get; init; }

    /// <summary>For a path which has a place for it and no comment yet.</summary>
    public string? Comment { get; init; }

    /// <summary>Drawn as long as the imported path is open, for comparison.</summary>
    public IReadOnlyList<IReadOnlyList<Vector3>> Others { get; init; } = Array.Empty<IReadOnlyList<Vector3>>();
}

/// <summary>
/// A read-only path overlay drawn by the waypoint render stage but not part of the editor (no
/// picking, no editing) - e.g. sniffed movement shown before importing. Engine thread only.
/// </summary>
public sealed class WaypointPreviewPath
{
    public required IReadOnlyList<Vector3> Points { get; init; }
    public Vector4 Color { get; init; } = new(0.8f, 0.4f, 1.0f, 1.0f);
    public WaypointPreviewStyle Style { get; init; }
}

public enum WaypointPreviewStyle
{
    /// <summary>With arrows and points</summary>
    Way,
    /// <summary>Not a way: no arrows and points</summary>
    Border,
    /// <summary>Through the air: dashed, with points only where it begins and ends</summary>
    Jump
}

/// <summary>From the documents: a path to open in the waypoint editor.</summary>
public sealed class WaypointImportRequestedEvent : PubSubEvent<WaypointImportRequest> { }
