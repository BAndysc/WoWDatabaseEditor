using TheEngine.Interfaces;
using TheMaths;
using WDE.MapSpawns.Models.Waypoints;

namespace WDE.SniffRenderer.Rendering;

/// <summary>Draws the way which the selected object goes in the sniff: where it came from in the last minutes and
/// where it is going to in the next ones (all the ways of a long sniff are a knot nobody can read). Where it jumps, or is
/// thrown, is an arc of another colour which says how high and how far. Where a creature goes in a fight is left out,
/// unless it does nothing else.</summary>
public sealed class ReplaySelectedPath
{
    // the places of a way are not nearer to each other than this, and there are not more of them than that
    private const float MinStep = 3;
    private const int MaxPoints = 3000;
    private const int ArcSteps = 41; // odd: begins and ends with a dash
    private static readonly Vector4 PathColor = new(0.3f, 0.9f, 1, 1);
    private static readonly Vector4 JumpColor = new(1, 0.45f, 0.9f, 1);
    private static readonly WorldTextStyle LabelStyle = new()
    {
        FontSize = 0.3f,
        VisibilityDistance = 150,
        HiddenByWorld = false,
        Color = JumpColor,
        BackgroundColor = new Vector4(0.03f, 0.03f, 0.04f, 0.7f),
    };
    private const float LabelGap = 0.6f;
    private const int MaxLabelLength = 64;
    // how much of the way is drawn, before and after the time of the replay, and after how long it is looked at again
    private const long ShownMs = 10 * 60 * 1000;
    private const long RefreshMs = 30 * 1000;

    private readonly ReplayScene scene;
    private readonly ReplayVehicleSystem vehicles;
    private readonly IWaypointEditorService waypoints;
    private readonly IUIManager ui;
    private readonly List<Vector3> points = new();
    private readonly List<WaypointPreviewPath> shown = new();
    private readonly List<SniffJump> shownJumps = new();
    private readonly List<SniffJump> jumps = new();
    private int shownIndex = -1;
    private int shownMap;
    private long shownTime;

    /// <summary>Off = no way is drawn</summary>
    public bool Enabled = true;

    public ReplaySelectedPath(ReplayScene scene, ReplayVehicleSystem vehicles, IWaypointEditorService waypoints, IUIManager ui)
    {
        this.scene = scene;
        this.vehicles = vehicles;
        this.waypoints = waypoints;
        this.ui = ui;
    }

    public void Update(int selected)
    {
        if (!Enabled || !scene.IsOnMap)
            selected = -1;
        long time = scene.Clock.Time;
        if (selected != shownIndex || selected >= 0 && (scene.MapId != shownMap || Math.Abs(time - shownTime) > RefreshMs))
        {
            Hide();
            shownIndex = selected;
            shownMap = scene.MapId;
            shownTime = time;
            if (selected >= 0 && !Collect(selected, time, ReplayScene.IsPlayer(scene.GetGuid(selected))))
                Collect(selected, time, true);
        }
        // others who draw ways empty the list of them when they change theirs
        if (shown.Count > 0 && !waypoints.PreviewPaths.Contains(shown[0]))
            waypoints.PreviewPaths.AddRange(shown);
        DrawLabels();
    }

    private void DrawLabels()
    {
        Span<char> text = stackalloc char[MaxLabelLength];
        foreach (var jump in shownJumps)
        {
            var top = jump.PlaceAt(0.5f);
            if (text.TryWrite($"{jump.Distance:0} yd far, {jump.Height:0.#} yd high, {jump.Seconds:0.0} s", out int length))
                ui.DrawWorldText(text[..length], top with { Z = top.Z + LabelGap }, in LabelStyle);
        }
    }

    public void Hide()
    {
        foreach (var path in shown)
            waypoints.PreviewPaths.Remove(path);
        shown.Clear();
        shownJumps.Clear();
        shownIndex = -1;
    }

    /// <returns>false when the object doesn't go anywhere</returns>
    private bool Collect(int index, long now, bool withFights)
    {
        var obj = scene.GetObject(index);
        long from = now - ShownMs, to = now + ShownMs;
        jumps.Clear();
        foreach (var jump in obj.Jumps)
        {
            if (jump.Start >= from && jump.Start <= to && IsShownAt(obj, jump.Start) && vehicles.Complete(jump) is { } complete)
                jumps.Add(complete);
        }
        float step = MinStep;
        while (CollectWith(obj, from, to, withFights, step) > MaxPoints)
            step *= 2;
        return shown.Count > 0;
    }

    // only where it was on the map which is shown, and not while it was gone
    private bool IsShownAt(SniffObject obj, long time) =>
        obj.ExistsAt(time) && (!scene.Replay.HasMapInfo || scene.Replay.MapId.GetValueAt(time) == scene.MapId) && scene.IsPlaced(obj, time);

    /// <returns>how many places the way has</returns>
    private int CollectWith(SniffObject obj, long from, long to, bool withFights, float step)
    {
        shown.Clear();
        shownJumps.Clear();
        points.Clear();
        int count = 0, nextJump = 0;
        for (int i = Math.Max(0, obj.Position.GetIndexAt(from)); i < obj.Position.Count; ++i)
        {
            long time = obj.Position.GetEntry(i).Time;
            if (time > to)
                break;
            for (; nextJump < jumps.Count && jumps[nextJump].Start <= time; ++nextJump)
                count += AddJump(jumps[nextJump]);
            // the arc is this part of the way
            if (nextJump > 0 && time <= jumps[nextJump - 1].End)
                continue;
            if (!withFights && obj.IsInCombat.GetValueAt(time) || !IsShownAt(obj, time))
                continue;
            var place = scene.GetPlaceAt(obj, time).XYZ();
            if (points.Count > 0 && Vector3.DistanceSquared(place, points[^1]) < step * step)
                continue;
            points.Add(place);
            count++;
        }
        for (; nextJump < jumps.Count; ++nextJump)
            count += AddJump(jumps[nextJump]);
        EndWay();
        return count;
    }

    private int AddJump(in SniffJump jump)
    {
        points.Add(jump.From);
        EndWay();
        var arc = new Vector3[ArcSteps + 1];
        for (int i = 0; i <= ArcSteps; ++i)
            arc[i] = jump.PlaceAt(i / (float)ArcSteps);
        shown.Add(new WaypointPreviewPath { Points = arc, Color = JumpColor, Style = WaypointPreviewStyle.Jump });
        shownJumps.Add(jump);
        points.Add(jump.To);
        return arc.Length;
    }

    private void EndWay()
    {
        if (points.Count > 1)
            shown.Add(new WaypointPreviewPath { Points = points.ToArray(), Color = PathColor });
        points.Clear();
    }
}
