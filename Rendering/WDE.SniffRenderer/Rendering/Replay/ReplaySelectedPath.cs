using TheMaths;
using WDE.MapSpawns.Models.Waypoints;

namespace WDE.SniffRenderer.Rendering;

/// <summary>Draws the way which the selected object goes in the sniff: where it came from in the last minutes and
/// where it is going to in the next ones (all the ways of a long sniff are a knot nobody can read). Where a creature goes in a
/// fight is left out, unless it does nothing else.</summary>
public sealed class ReplaySelectedPath
{
    // the places of a way are not nearer to each other than this, and there are not more of them than that
    private const float MinStep = 3;
    private const int MaxPoints = 3000;
    private static readonly Vector4 PathColor = new(0.3f, 0.9f, 1, 1);
    // how much of the way is drawn, before and after the time of the replay, and after how long it is looked at again
    private const long ShownMs = 10 * 60 * 1000;
    private const long RefreshMs = 30 * 1000;

    private readonly ReplayScene scene;
    private readonly IWaypointEditorService waypoints;
    private readonly List<Vector3> points = new();
    private WaypointPreviewPath? shown;
    private int shownIndex = -1;
    private int shownMap;
    private long shownTime;

    /// <summary>Off = no way is drawn</summary>
    public bool Enabled = true;

    public ReplaySelectedPath(ReplayScene scene, IWaypointEditorService waypoints)
    {
        this.scene = scene;
        this.waypoints = waypoints;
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
            if (selected >= 0 && (Collect(selected, time, ReplayScene.IsPlayer(scene.GetGuid(selected))) || Collect(selected, time, true)))
                shown = new WaypointPreviewPath { Points = points.ToArray(), Color = PathColor };
        }
        // others who draw ways empty the list of them when they change theirs
        if (shown != null && !waypoints.PreviewPaths.Contains(shown))
            waypoints.PreviewPaths.Add(shown);
    }

    public void Hide()
    {
        if (shown != null)
            waypoints.PreviewPaths.Remove(shown);
        shown = null;
        shownIndex = -1;
    }

    /// <returns>false when the object doesn't go anywhere</returns>
    private bool Collect(int index, long now, bool withFights)
    {
        var obj = scene.GetObject(index);
        long from = now - ShownMs, to = now + ShownMs;
        float step = MinStep;
        do
        {
            points.Clear();
            Vector3 last = default;
            for (int i = Math.Max(0, obj.Position.GetIndexAt(from)); i < obj.Position.Count; ++i)
            {
                long time = obj.Position.GetEntry(i).Time;
                if (time > to)
                    break;
                if (!withFights && obj.IsInCombat.GetValueAt(time))
                    continue;
                // only where it was on the map which is shown, and not while it was gone
                if (!obj.ExistsAt(time) || scene.Replay.HasMapInfo && scene.Replay.MapId.GetValueAt(time) != scene.MapId ||
                    !scene.IsPlaced(obj, time))
                    continue;
                var place = scene.GetPlaceAt(obj, time).XYZ();
                if (points.Count > 0 && Vector3.DistanceSquared(place, last) < step * step)
                    continue;
                points.Add(place);
                last = place;
            }
            step *= 2;
        } while (points.Count > MaxPoints);
        return points.Count > 1;
    }
}
