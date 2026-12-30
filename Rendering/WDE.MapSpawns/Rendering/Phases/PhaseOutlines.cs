using TheEngine;
using TheEngine.Interfaces;
using WDE.MapRenderer.Managers;
using WDE.MapSpawns.Models;
using WDE.MapSpawns.Models.Phases;
using WDE.MapSpawns.Models.Waypoints;
using WDE.MapSpawns.ViewModels;

namespace WDE.MapSpawns.Rendering.Phases;

/// <summary>Lines on the ground around the spawns of each phase nearby, and along the borders of the areas which give the
/// edited phase. The ground heights are read a few in each frame.</summary>
public sealed class PhaseOutlines
{
    private const float Range = 350;
    private const float MoveBeforeRebuild = 60;
    private const float ClusterDistance = 45;
    private const float Margin = 6;
    private const float Step = 5;
    private const int MaxPhases = 10;
    private const int HeightsPerFrame = 120;
    private const float AboveGround = 0.4f;
    // the ground under a bridge or a floor far from the spawns is not where they are
    private const float MaxHeightDifference = 25;
    private const float AreaSquare = 100f / 3f;
    private const int AreaSquares = 40;
    // the names far away would only cover each other
    private const float LabelDistance = 180;
    private const float LabelHeight = 1.5f;
    private const float LabelSpacing = 70;
    private const float LabelLift = 0.35f;

    private static readonly Vector4 AreaColor = new(1f, 1f, 1f, 0.55f);
    private static readonly Vector4[] Palette =
    {
        new(1.00f, 0.60f, 0.15f, 0.9f), new(0.30f, 0.75f, 1.00f, 0.9f), new(0.95f, 0.40f, 0.75f, 0.9f), new(0.95f, 0.90f, 0.30f, 0.9f),
        new(0.65f, 0.50f, 1.00f, 0.9f), new(1.00f, 0.35f, 0.30f, 0.9f), new(0.25f, 0.90f, 0.85f, 0.9f), new(0.75f, 0.60f, 0.45f, 0.9f),
    };

    private readonly ISpawnPhaseService phases;
    private readonly ISpawnsContainer spawnsContainer;
    private readonly IGameContext gameContext;
    private readonly IWaypointEditorService paths;
    private readonly IWorldSpawnEditService editService;
    private readonly IUIManager uiManager;

    private readonly Dictionary<uint, Vector4> colors = new();
    private readonly List<PhaseUsage> nearby = new();
    private readonly List<SpawnInstance> spawnsScratch = new();
    private readonly List<(List<Vector3> points, Vector4 color, string label, float lift)> toMeasure = new();
    private readonly List<(string text, Vector3 position, Vector4 color, float lift)> nextLabels = new(), labels = new();
    private int measuredLines, measuredPoints;
    private readonly List<WaypointPreviewPath> next = new();
    private readonly List<WaypointPreviewPath> shown = new();
    private (Vector3 position, int map, int revision, int loaded, uint? phase, bool areas, bool areasKnown, bool outlines) builtFor;
    private bool built;
    // new spawns appear when their models are loaded, some time after the edit
    private const float RebuildAfterEdit = 1500;
    private float rebuildIn;

    public PhaseOutlines(ISpawnPhaseService phases, ISpawnsContainer spawnsContainer, IGameContext gameContext,
        IWaypointEditorService paths, IWorldSpawnEditService editService, IUIManager uiManager)
    {
        this.phases = phases;
        this.spawnsContainer = spawnsContainer;
        this.gameContext = gameContext;
        this.paths = paths;
        this.editService = editService;
        this.uiManager = uiManager;
    }

    public bool ShowOutlines { get; set; } = true;
    public bool ShowAreas { get; set; } = true;

    /// <summary>The phases which have spawns around the camera.</summary>
    public IReadOnlyList<PhaseUsage> Nearby => nearby;

    public Vector4 ColorOf(uint phase)
    {
        if (!colors.TryGetValue(phase, out var color))
            colors[phase] = color = Palette[colors.Count % Palette.Length];
        return color;
    }

    public void Update(float delta)
    {
        var position = gameContext.CameraManager.Position;
        int loaded = spawnsContainer.IsLoading ? 0 : 1;
        bool areasKnown = phases.WorkingPhase is { } working && phases.AreasOf(working) != null;
        var state = (position, (int)gameContext.CurrentMapId, editService.Revision, loaded, phases.WorkingPhase, ShowAreas, areasKnown, ShowOutlines);
        if (!built || state with { position = default } != builtFor with { position = default } ||
            Vector3.DistanceSquared(position, builtFor.position) > MoveBeforeRebuild * MoveBeforeRebuild ||
            rebuildIn > 0 && (rebuildIn -= delta) <= 0)
        {
            if (state.Revision != builtFor.revision)
                rebuildIn = RebuildAfterEdit;
            built = true;
            builtFor = state;
            Rebuild(position);
        }
        Measure();
        DrawLabels(position);
    }

    private void DrawLabels(Vector3 camera)
    {
        foreach (var (text, place, color, lift) in labels)
        {
            if (Vector3.DistanceSquared(place, camera) < LabelDistance * LabelDistance)
                uiManager.DrawWorldText(text, place, new WorldTextStyle { Color = color with { W = 1 }, Lift = lift, HiddenByWorld = false });
        }
    }

    public void Clear()
    {
        if (!built)
            return;
        built = false;
        toMeasure.Clear();
        next.Clear();
        nextLabels.Clear();
        HideShown();
    }

    private void HideShown()
    {
        foreach (var path in shown)
            paths.PreviewPaths.Remove(path);
        shown.Clear();
        labels.Clear();
    }

    private void Rebuild(Vector3 center)
    {
        toMeasure.Clear();
        next.Clear();
        nextLabels.Clear();
        measuredLines = measuredPoints = 0;

        nearby.Clear();
        foreach (var usage in phases.CountOnMap(center, Range))
        {
            if (usage.Nearby > 0 && nearby.Count < MaxPhases)
                nearby.Add(usage);
        }

        if (ShowOutlines)
        {
            spawnsScratch.Clear();
            spawnsContainer.Spawns.GetChildren(spawnsScratch);
            var positions = nearby.ToDictionary(u => u.Phase, _ => new List<Vector3>());
            foreach (var spawn in spawnsScratch)
            {
                var place = spawn.WorldObject?.Position ?? spawn.Position;
                if (phases.IsDefault(spawn.Phase) || Vector3.DistanceSquared(place, center) > Range * Range)
                    continue;
                foreach (var phase in phases.PhasesOf(spawn.Phase))
                {
                    if (positions.TryGetValue(phase, out var list))
                        list.Add(place);
                }
            }
            spawnsScratch.Clear();

            int index = 0;
            foreach (var (phase, points) in positions)
            {
                // two phases with the same spawns must not hide each other's line
                float margin = Margin + 0.6f * index;
                // nor each other's name
                float lift = LabelLift * index++;
                string name = phases.NameOf(phase);
                foreach (var cluster in PhaseShapes.Cluster(points, ClusterDistance))
                    toMeasure.Add((PhaseShapes.Outline(cluster, margin, Step), ColorOf(phase), name, lift));
            }
        }

        if (ShowAreas && phases.WorkingPhase is { } working && phases.AreasOf(working) is { Areas.Count: > 0 } areas)
            AddAreas(areas.Areas, center, $"Areas with phase {phases.NameOf(working)}");
    }

    private void AddAreas(IReadOnlyList<uint> areas, Vector3 center, string name)
    {
        // the squares of the world in which the areas are stored
        float originX = (MathF.Floor(center.X / AreaSquare) - AreaSquares / 2) * AreaSquare;
        float originY = (MathF.Floor(center.Y / AreaSquare) - AreaSquares / 2) * AreaSquare;
        var inside = new bool[AreaSquares, AreaSquares];
        for (int x = 0; x < AreaSquares; x++)
        {
            for (int y = 0; y < AreaSquares; y++)
            {
                var place = new Vector3(originX + (x + 0.5f) * AreaSquare, originY + (y + 0.5f) * AreaSquare, center.Z);
                inside[x, y] = gameContext.ZoneAreaManager.GetTerrainAreaId((int)gameContext.CurrentMapId, place) is { } area && IsIn((uint)area, areas);
            }
        }

        foreach (var (x0, y0, x1, y1) in PhaseShapes.Borders(AreaSquares, (x, y) => inside[x, y]))
        {
            var from = new Vector3(originX + x0 * AreaSquare, originY + y0 * AreaSquare, center.Z);
            var to = new Vector3(originX + x1 * AreaSquare, originY + y1 * AreaSquare, center.Z);
            int parts = Math.Max(1, (int)(Vector3.Distance(from, to) / (AreaSquare / 4)));
            var line = new List<Vector3>(parts + 1);
            for (int i = 0; i <= parts; i++)
                line.Add(Vector3.Lerp(from, to, i / (float)parts));
            toMeasure.Add((line, AreaColor, name, 0));
        }
    }

    /// <summary>An area is also in all areas above it.</summary>
    private unsafe bool IsIn(uint area, IReadOnlyList<uint> areas)
    {
        for (int depth = 0; area != 0 && depth < 8; depth++)
        {
            if (areas.Contains(area))
                return true;
            if (!gameContext.DbcManager.AreaTableStore.TryGetValue(area, out var data))
                return false;
            area = data->ParentAreaId;
        }
        return false;
    }

    /// <summary>A long line has its name in many places: who stands inside sees only a part of it.</summary>
    private void AddLabels(List<Vector3> points, Vector4 color, string label, float lift, bool isArea)
    {
        var up = new Vector3(0, 0, LabelHeight);
        // the border of an area is made of many lines, an outline is one
        int first = isArea ? 0 : nextLabels.Count;
        if (!isArea && points.Count > 0)
            nextLabels.Add((label, points.MinBy(p => Vector3.DistanceSquared(p, builtFor.position)) + up, color, lift));
        foreach (var point in points)
        {
            bool isFar = true;
            for (int i = first; i < nextLabels.Count && isFar; i++)
                isFar = nextLabels[i].text != label || Vector3.DistanceSquared(nextLabels[i].position, point + up) > LabelSpacing * LabelSpacing;
            if (isFar)
                nextLabels.Add((label, point + up, color, lift));
        }
    }

    private void Measure()
    {
        if (toMeasure.Count == 0)
        {
            if (shown.Count > 0 && next.Count == 0 && measuredLines == 0)
                HideShown();
            return;
        }

        int budget = HeightsPerFrame;
        while (measuredLines < toMeasure.Count && budget > 0)
        {
            var (points, color, label, lift) = toMeasure[measuredLines];
            bool isArea = color == AreaColor;
            while (measuredPoints < points.Count && budget-- > 0)
            {
                var point = points[measuredPoints];
                float height = gameContext.ChunkManager.HeightAtPosition(point.X, point.Y, point.Z) is { } ground &&
                               (isArea || MathF.Abs(ground - point.Z) < MaxHeightDifference) ? ground : point.Z;
                points[measuredPoints] = point with { Z = height + AboveGround };
                // the ground along a border is not the one of the camera, but close to the one of the point before
                if (isArea && measuredPoints + 1 < points.Count)
                    points[measuredPoints + 1] = points[measuredPoints + 1] with { Z = height };
                measuredPoints++;
            }
            if (measuredPoints < points.Count)
                return;
            next.Add(new WaypointPreviewPath { Points = points, Color = color, Style = WaypointPreviewStyle.Border });
            AddLabels(points, color, label, lift, isArea);
            measuredLines++;
            measuredPoints = 0;
        }

        if (measuredLines < toMeasure.Count)
            return;
        HideShown();
        shown.AddRange(next);
        paths.PreviewPaths.AddRange(next);
        next.Clear();
        labels.AddRange(nextLabels);
        nextLabels.Clear();
        toMeasure.Clear();
    }
}
