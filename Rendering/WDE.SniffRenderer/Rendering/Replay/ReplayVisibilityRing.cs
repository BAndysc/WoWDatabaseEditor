using TheMaths;
using WDE.PacketViewer.Processing.Processors.Utils;
using WDE.MapRenderer.Managers;
using WDE.MapSpawns.Models.Waypoints;

namespace WDE.SniffRenderer.Rendering;

/// <summary>Draws around the player how far it sees others, as the sniff tells it (<see cref="SniffVisibility"/>):
/// what is outside of the circle the server had not told the player of yet.</summary>
public sealed class ReplayVisibilityRing
{
    private const int Points = 72;
    private const float OverGround = 0.5f;
    private static readonly Vector4 RingColor = new(1, 0.85f, 0.3f, 1);
    // to look for the ground costs a ray through the world: one place of the circle every few frames, the
    // others keep what was found for them the last time round
    private const int FramesBetweenLooks = 3;
    // a floor this far above or below the player is another one
    private const float MaxGroundDifference = 60;

    private readonly ReplayScene scene;
    private readonly ReplayCamera camera;
    private readonly IGameContext gameContext;
    private readonly IWaypointEditorService waypoints;
    private readonly Vector3[] ring = new Vector3[Points + 1];
    // how much higher than the player the ground is at each place of the circle
    private readonly float[] lifts = new float[Points];
    private readonly WaypointPreviewPath path;
    private int frame, next;
    private Vector3 lastCenter;
    private float lastRange;
    private const float MaxStep = 30;
    private bool shown;

    /// <summary>Off = no circle is drawn</summary>
    public bool Enabled;

    /// <summary>How far the player sees on the map it is on now, 0 when the sniff doesn't tell</summary>
    public float Range { get; private set; }
    /// <summary>From how far the things which are seen from far away are seen, 0 when the sniff has none</summary>
    public float FarRange { get; private set; }
    // the map which the two are of
    private int rangesOfMap = int.MinValue;

    public ReplayVisibilityRing(ReplayScene scene, ReplayCamera camera, IGameContext gameContext, IWaypointEditorService waypoints)
    {
        this.scene = scene;
        this.camera = camera;
        this.gameContext = gameContext;
        this.waypoints = waypoints;
        path = new WaypointPreviewPath { Points = ring, Color = RingColor };
    }

    public void Update()
    {
        if (scene.MapId != rangesOfMap)
        {
            rangesOfMap = scene.MapId;
            var seen = scene.Replay.GetVisibility(scene.MapId);
            Range = seen.Range;
            FarRange = seen.FarRange;
        }
        if (!Enabled || Range <= 0 || !scene.IsOnMap || camera.PlayerPlace is not { } place)
        {
            Hide();
            return;
        }

        var center = new Vector3(place.X, place.Y, place.Z);
        // somewhere else all at once (a teleport, another map, another range): the ground which was found is not
        // the ground there
        if (Vector3.DistanceSquared(center, lastCenter) > MaxStep * MaxStep || Range != lastRange)
            Array.Clear(lifts);
        lastCenter = center;
        lastRange = Range;
        if (++frame >= FramesBetweenLooks)
        {
            frame = 0;
            var (sin, cos) = MathF.SinCos(next * MathF.Tau / Points);
            var ground = gameContext.ChunkManager.HeightAtPosition(center.X + cos * Range, center.Y + sin * Range, center.Z);
            lifts[next] = ground is { } height && MathF.Abs(height - center.Z) < MaxGroundDifference ? height - center.Z : 0;
            next = (next + 1) % Points;
        }
        for (int i = 0; i < Points; ++i)
        {
            var (sin, cos) = MathF.SinCos(i * MathF.Tau / Points);
            ring[i] = new Vector3(center.X + cos * Range, center.Y + sin * Range, center.Z + lifts[i] + OverGround);
        }
        ring[Points] = ring[0];

        // others who draw ways empty the list of them when they change theirs
        if (!shown || !waypoints.PreviewPaths.Contains(path))
            waypoints.PreviewPaths.Add(path);
        shown = true;
    }

    public void Hide()
    {
        if (shown)
            waypoints.PreviewPaths.Remove(path);
        shown = false;
    }
}
