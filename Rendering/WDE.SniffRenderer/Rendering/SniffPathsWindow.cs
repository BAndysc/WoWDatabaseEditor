using Hexa.NET.ImGui;
using TheMaths;
using WDE.Common.Database;
using WDE.MapSpawns.Models.Waypoints;
using WDE.PacketViewer.Processing.Processors;
using WowPacketParser.Proto;

namespace WDE.SniffRenderer.Rendering;

/// <summary>
/// The "sniffed paths" browser for one sniffed npc: lists its recorded movement paths (grouped -
/// a patrol loop repeated N times collapses into one row with "seen N×"), shows them in the world
/// as read-only ribbons via <see cref="IWaypointEditorService.PreviewPaths"/> (hover highlights),
/// and imports a path into the 3D waypoint editor (<see cref="IWaypointEditorService.RequestImportPath"/> -
/// exact sniffed spline points, waits as delays, auto-attach to the matching creature spawn).
/// Engine thread only.
/// </summary>
public class SniffPathsWindow
{
    private readonly SniffReplay replay;
    private readonly ICachedDatabaseProvider databaseProvider;
    private readonly IWaypointEditorService waypointService;

    private UniversalGuid guid;
    private IWaypointProcessor.UnitMovementState? movement;
    private float randomness;
    private readonly List<PathGroup> groups = new();
    private bool isOpen;
    private bool showInWorld = true;
    private int hoveredGroup = -1;
    /// <summary>The ribbons of this window: others show paths, too.</summary>
    private readonly List<WaypointPreviewPath> published = new();
    private int publishedHover;
    private UniversalGuid publishedFor;

    // two same-shape paths still count as one when every point is within this distance
    private const float GroupToleranceSq = 1.5f * 1.5f;
    private const float LoopMaxGap = 5f;

    private static readonly Vector4 HighlightColor = new(1f, 1f, 1f, 1f);
    private static readonly Vector4[] Palette =
    {
        new(0.85f, 0.45f, 1.00f, 1f),
        new(0.35f, 0.85f, 0.45f, 1f),
        new(1.00f, 0.55f, 0.25f, 1f),
        new(0.35f, 0.70f, 1.00f, 1f),
        new(1.00f, 0.35f, 0.50f, 1f),
        new(0.90f, 0.90f, 0.35f, 1f),
    };

    private class PathGroup
    {
        public IWaypointProcessor.Path Representative = null!;
        public List<Vector3> FlatPoints = new();
        public int SeenCount;
        public float Length;
        public bool IsLoop;
        public bool HasWaits;
    }

    private readonly ReplayWindowPlaces places;
    private readonly int number;

    public SniffPathsWindow(SniffReplay replay,
        ICachedDatabaseProvider databaseProvider,
        IWaypointEditorService waypointService,
        ReplayWindowPlaces places,
        int number)
    {
        this.places = places;
        this.number = number;
        this.replay = replay;
        this.databaseProvider = databaseProvider;
        this.waypointService = waypointService;
    }

    public void Open(UniversalGuid guid)
    {
        this.guid = guid;
        movement = replay.Movements.GetValueOrDefault(guid);
        randomness = replay.MovementRandomness.GetValueOrDefault(guid);
        hoveredGroup = -1;

        groups.Clear();
        if (movement != null)
        {
            foreach (var path in movement.Paths)
            {
                var flat = Flatten(path);
                if (flat.Count < 2)
                    continue;

                var match = groups.FirstOrDefault(g => SameGeometry(g.FlatPoints, flat));
                if (match != null)
                {
                    match.SeenCount++;
                    continue;
                }

                float length = 0;
                for (int i = 0; i < flat.Count - 1; ++i)
                    length += (flat[i + 1] - flat[i]).Length();

                groups.Add(new PathGroup
                {
                    Representative = path,
                    FlatPoints = flat,
                    SeenCount = 1,
                    Length = length,
                    IsLoop = (flat[^1] - flat[0]).Length() < LoopMaxGap,
                    HasWaits = path.Segments.Any(s => s.Wait.HasValue),
                });
            }
        }

        isOpen = true;
    }

    public void Close() => isOpen = false;

    /// <summary>Publishes/withdraws the world ribbons. Call once per frame on the engine thread.</summary>
    public void Update()
    {
        if (!isOpen || !showInWorld)
        {
            Withdraw();
            return;
        }

        if (published.Count == groups.Count && publishedHover == hoveredGroup && publishedFor == guid)
            return;
        Withdraw();
        for (int i = 0; i < groups.Count; ++i)
        {
            published.Add(new WaypointPreviewPath
            {
                Points = groups[i].FlatPoints,
                Color = i == hoveredGroup ? HighlightColor : Palette[i % Palette.Length],
            });
        }
        waypointService.PreviewPaths.AddRange(published);
        (publishedHover, publishedFor) = (hoveredGroup, guid);
    }

    private void Withdraw()
    {
        foreach (var path in published)
            waypointService.PreviewPaths.Remove(path);
        published.Clear();
    }

    public void RenderGUI()
    {
        if (!isOpen)
            return;

        var name = databaseProvider.GetCachedCreatureTemplate(guid.Entry)?.Name ?? "Unknown";
        ImGui.SetNextWindowSize(new System.Numerics.Vector2(430, 260), ImGuiCond.FirstUseEver);
        // ImGui's default (60, 60) is on top of the docked Spawns panel and the Sniff Replay window: open it
        // in the upper middle of the view, left of the spawn inspector
        var viewport = ImGui.GetMainViewport();
        places.Place(ReplayWindowKind.Paths, number, new System.Numerics.Vector2(viewport.Pos.X + 660, viewport.Pos.Y + 110));
        bool isVisible = ImGui.Begin($"Sniffed paths - {name} ({guid.Entry})###sniffed_paths{ReplayWindowPlaces.IdSuffix(number)}", ref isOpen);
        places.Began(ReplayWindowKind.Paths);
        if (!isVisible)
        {
            ImGui.End();
            return;
        }

        ImGui.Checkbox("Show in world"u8, ref showInWorld);
        if (randomness > 0.5f)
            ImGui.TextColored(new System.Numerics.Vector4(1f, 0.7f, 0.2f, 1f),
                $"movement looks mostly random ({randomness:P0}) - probably not a real patrol");

        if (groups.Count == 0)
        {
            ImGui.TextDisabled("no usable movement recorded for this object"u8);
            ImGui.End();
            return;
        }

        ImGui.Separator();

        int newHovered = -1;
        for (int i = 0; i < groups.Count; ++i)
        {
            var g = groups[i];
            var c = Palette[i % Palette.Length];
            ImGui.TextColored(new System.Numerics.Vector4(c.X, c.Y, c.Z, 1f), "●"u8);
            if (ImGui.IsItemHovered())
                newHovered = i;
            ImGui.SameLine();

            var label = $"Path {i + 1} - {g.FlatPoints.Count} pts, {g.Length:0.#}y"
                        + (g.IsLoop ? ", loop" : "")
                        + (g.HasWaits ? ", waits" : "")
                        + (g.SeenCount > 1 ? $", seen {g.SeenCount}×" : "");
            ImGui.Selectable(label, i == hoveredGroup, ImGuiSelectableFlags.None,
                new System.Numerics.Vector2(ImGui.GetContentRegionAvail().X - 70, 0));
            if (ImGui.IsItemHovered())
                newHovered = i;

            ImGui.SameLine();
            if (ImGui.SmallButton($"Import##group{i}"))
                Import(new[] { g.Representative });
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("Import into the waypoint editor (exact sniffed points, waits as delays;\nattaches to the matching creature spawn when one stands nearby)"u8);
        }
        hoveredGroup = newHovered;

        if (movement != null && movement.Paths.Count > 1)
        {
            ImGui.Separator();
            if (ImGui.Button("Import ALL paths as one (pauses become delays)"u8))
                Import(movement.Paths);
        }

        ImGui.End();
    }

    private void Import(IEnumerable<IWaypointProcessor.Path> paths)
    {
        var points = BuildUniversalPoints(paths);
        if (points.Count < 2)
            return;
        waypointService.RequestImportPath(new WaypointImportRequest
        {
            Points = points,
            AttachEntry = guid.Type is UniversalHighGuid.Creature or UniversalHighGuid.Vehicle ? guid.Entry : 0,
            AttachHint = new Vector3(points[0].X, points[0].Y, points[0].Z),
        });
    }

    // Sniffed movement -> editable waypoints: exact spline points, consecutive duplicates dropped,
    // sub-800ms in-path waits AND the long between-path pauses both land as the standing point's
    // delay, a final LookOrientation lands as the last point's orientation.
    private static List<UniversalWaypoint> BuildUniversalPoints(IEnumerable<IWaypointProcessor.Path> paths)
    {
        var result = new List<UniversalWaypoint>();
        DateTime? previousPathEnd = null;

        foreach (var path in paths)
        {
            if (previousPathEnd != null && result.Count > 0)
            {
                var pause = (path.PathStartTime - previousPathEnd.Value).TotalMilliseconds;
                if (pause is > 0 and < 3_600_000)
                    AddDelay(result, (uint)pause);
            }

            foreach (var segment in path.Segments)
            {
                if (segment.Wait is { } wait && result.Count > 0)
                    AddDelay(result, (uint)wait.TotalMilliseconds);

                foreach (var wp in segment.Waypoints)
                {
                    if (result.Count > 0)
                    {
                        var last = result[^1];
                        var dx = last.X - wp.X;
                        var dy = last.Y - wp.Y;
                        var dz = last.Z - wp.Z;
                        if (dx * dx + dy * dy + dz * dz < 0.01f)
                            continue;
                    }
                    result.Add(new UniversalWaypoint { X = wp.X, Y = wp.Y, Z = wp.Z });
                }

                if (segment.FinalOrientation is { } orientation && result.Count > 0)
                {
                    var last = result[^1];
                    last.Orientation = orientation;
                    result[^1] = last;
                }
            }

            previousPathEnd = path.PathStartTime + TimeSpan.FromMilliseconds(path.TotalMoveTime);
        }

        return result;
    }

    private static void AddDelay(List<UniversalWaypoint> points, uint delayMs)
    {
        var last = points[^1];
        last.Delay = (last.Delay ?? 0) + delayMs;
        points[^1] = last;
    }

    /// <summary>True when the window would list at least one path (one with two or more points); the context
    /// menu offers "Sniffed paths..." only then.</summary>
    public static bool HasUsablePath(IWaypointProcessor.UnitMovementState? movement) =>
        movement != null && movement.Paths.Any(p => Flatten(p).Count >= 2);

    private static List<Vector3> Flatten(IWaypointProcessor.Path path)
    {
        var flat = new List<Vector3>();
        foreach (var segment in path.Segments)
            foreach (var wp in segment.Waypoints)
            {
                var v = new Vector3(wp.X, wp.Y, wp.Z);
                if (flat.Count > 0 && (flat[^1] - v).LengthSquared() < 0.01f)
                    continue;
                flat.Add(v);
            }
        return flat;
    }

    private static bool SameGeometry(List<Vector3> a, List<Vector3> b)
    {
        if (a.Count != b.Count)
            return false;
        for (int i = 0; i < a.Count; ++i)
            if ((a[i] - b[i]).LengthSquared() > GroupToleranceSq)
                return false;
        return true;
    }
}
