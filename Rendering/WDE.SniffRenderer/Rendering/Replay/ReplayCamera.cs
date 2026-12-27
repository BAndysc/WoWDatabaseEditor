using TheMaths;
using WDE.MapRenderer.Managers;

namespace WDE.SniffRenderer.Rendering;

/// <summary>Moves the camera to where the replay is.</summary>
public sealed class ReplayCamera
{
    private static readonly Vector3 Above = new(0, 0, 15);

    private readonly ReplayScene scene;
    private readonly IGameContext gameContext;
    /// <summary>The camera goes with the player while the replay plays</summary>
    public bool FollowsPlayer;

    public ReplayCamera(ReplayScene scene, IGameContext gameContext)
    {
        this.scene = scene;
        this.gameContext = gameContext;
    }

    /// <summary>null when the sniff doesn't have the player</summary>
    public Vector4? PlayerPlace => scene.Replay.AllObjects.TryGetValue(scene.Replay.PlayerGuid, out var player)
        ? scene.GetPlaceAt(player, scene.Clock.Time)
        : null;

    /// <summary>Camera above a place of the replay: switches the 3D view to the sniff's map first if needed.</summary>
    public void GoTo(Vector4 place)
    {
        var position = place.XYZ() + Above;
        if (scene.IsOnMap)
            gameContext.CameraManager.Relocate(position);
        else
            gameContext.SetMap(scene.MapId, position);
    }

    public void Update()
    {
        if (FollowsPlayer && scene.Clock.Playing && PlayerPlace is { } place)
            GoTo(place);
    }
}
