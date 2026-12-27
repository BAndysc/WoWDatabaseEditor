using TheEngine.PhysicsSystem;
using TheMaths;
using WDE.MapRenderer.Managers;
using WDE.MapRenderer.Managers.Entities;
using WowPacketParser.Proto;

namespace WDE.SniffRenderer.Rendering;

/// <summary>Moves the camera to where the replay is.</summary>
public sealed class ReplayCamera
{
    // from where somebody is looked at: from behind and a bit above
    private const float Distance = 12;
    private const float Height = 5;
    private const float LookAtHeight = 1.5f;
    // a longer step is a teleport: the camera goes to look at the player again
    private const float MaxFollowedStep = 60;
    // the camera stays this high over the ground near the player; a floor further than that up or down is another one
    private const float MinHeightOverGround = 1.5f;
    private const float MaxGroundDifference = 25;
    // a wall between the player and the camera brings the camera before it, but not into the player
    private const float WallMargin = 0.4f;
    private const float MinDistance = 1.5f;
    // further than this in one frame nobody moves the camera by hand
    private const float MaxStepByHand = 20;
    // a sniff without the player: the camera is taken to the units when none of them is this near
    private const float MaxDistanceFromUnits = 150;
    private const int FramesBetweenLooksForUnits = 60;

    private readonly ReplayScene scene;
    private readonly IGameContext gameContext;
    /// <summary>The camera goes with the player while the replay plays</summary>
    public bool FollowsPlayer;
    // where the player was when the camera went with it the last time
    private Vector3? followed;
    // where the camera is kept from the player, and where it was put: nearer than the first when a wall is in the way
    private Vector3 offset;
    private Vector3 placed;

    public ReplayCamera(ReplayScene scene, IGameContext gameContext)
    {
        this.scene = scene;
        this.gameContext = gameContext;
    }

    /// <summary>null when the sniff doesn't have the player</summary>
    public Vector4? PlayerPlace => scene.Replay.AllObjects.TryGetValue(scene.Replay.PlayerGuid, out var player)
        ? scene.GetPlaceAt(player, scene.Clock.Time)
        : null;

    /// <summary>Where the nearest unit which is there now is, with how far from the camera it is (0 when the view
    /// shows another map: then any of them is as good). For sniffs which don't have the player (not all the clients'
    /// movement is understood): without it the camera stayed where the map was opened, far from everything.</summary>
    public (Vector4 Place, float Distance)? NearestUnit()
    {
        long time = scene.Clock.Time;
        var camera = gameContext.CameraManager.Position;
        bool onMap = scene.IsOnMap;
        (Vector4, float)? nearest = null;
        float nearestSquared = float.MaxValue;
        // all of the sniff, not what the scene shows now: on another map it shows nothing
        foreach (var (guid, unit) in scene.Replay.AllObjects)
        {
            if (guid.Type is not (UniversalHighGuid.Creature or UniversalHighGuid.Vehicle or UniversalHighGuid.Pet) ||
                unit.Position.Count == 0 || !unit.Exists.GetValueAt(time))
                continue;
            var place = scene.GetPlaceAt(unit, time);
            if (place.XYZ() == Vector3.Zero)
                continue; // where it is was not in the sniff
            if (!onMap)
                return (place, 0);
            float squared = Vector3.DistanceSquared(place.XYZ(), camera);
            if (squared < nearestSquared)
            {
                nearestSquared = squared;
                nearest = (place, MathF.Sqrt(squared));
            }
        }
        return nearest;
    }

    /// <summary>The player, or without one a unit to look at.</summary>
    public Vector4? PlaceToGoTo => PlayerPlace ?? NearestUnit()?.Place;

    private int framesSinceLookForUnits;

    // without the player there is nobody to go with: the camera is only kept where something is
    private void StayNearUnits()
    {
        if (++framesSinceLookForUnits < FramesBetweenLooksForUnits)
            return;
        framesSinceLookForUnits = 0;
        if (NearestUnit() is { } nearest && (!scene.IsOnMap || nearest.Distance > MaxDistanceFromUnits))
            GoTo(nearest.Place);
    }

    /// <summary>Camera behind somebody who is at a place of the replay: switches the 3D view to the sniff's map first if needed.</summary>
    public void GoTo(Vector4 place)
    {
        var (sin, cos) = MathF.SinCos(place.W);
        var position = place.XYZ() - new Vector3(cos, sin, 0) * Distance + new Vector3(0, 0, Height);
        if (!scene.IsOnMap)
            gameContext.SetMap(scene.MapId, position);
        // the load of a map only moves the camera, the direction stays
        gameContext.CameraManager.LookAt(position, place.XYZ() + new Vector3(0, 0, LookAtHeight));
        followed = place.XYZ();
    }

    /// <summary>A camera which goes down a slope with the player would end under the ground.</summary>
    private Vector3 KeepAboveGround(Vector3 camera, float playerHeight)
    {
        // the floor which the player is on, not a ceiling over it or another floor far below
        if (gameContext.ChunkManager.HeightAtPosition(camera.X, camera.Y, playerHeight) is { } ground &&
            MathF.Abs(ground - playerHeight) < MaxGroundDifference && camera.Z < ground + MinHeightOverGround)
            camera.Z = ground + MinHeightOverGround;
        return camera;
    }

    /// <summary>A camera behind a wall sees nothing of the player: it comes closer, to the near side of the wall.</summary>
    private Vector3 KeepInSight(Vector3 camera, Vector3 player)
    {
        var eyes = player + new Vector3(0, 0, LookAtHeight);
        var toCamera = camera - eyes;
        float distance = toCamera.Length();
        if (distance < MinDistance)
            return camera;
        var direction = toCamera / distance;
        if (gameContext.RaycastSystem.Raycast(new Ray(eyes, direction), null, false, Collisions.COLLISION_MASK_STATIC) is not { } hit)
            return camera;
        float free = Vector3.Distance(hit.Item2, eyes) - WallMargin;
        return free < distance ? eyes + direction * MathF.Max(free, MinDistance) : camera;
    }

    /// <summary>The camera goes along with the player and keeps looking the way it was turned.</summary>
    public void Update()
    {
        if (!FollowsPlayer)
        {
            followed = null;
            return;
        }
        if (PlayerPlace is not { } place)
        {
            followed = null;
            StayNearUnits();
            return;
        }

        var position = place.XYZ();
        var camera = gameContext.CameraManager.Position;
        // a camera which is suddenly far from where it was put was not moved by hand: e.g. the map which has just
        // been loaded puts it back where it was when the load started
        if (followed is not { } last || !scene.IsOnMap || Vector3.Distance(last, position) > MaxFollowedStep ||
            Vector3.Distance(camera, placed) > MaxStepByHand)
        {
            GoTo(place);
            offset = gameContext.CameraManager.Position - position;
            placed = gameContext.CameraManager.Position;
        }
        else
        {
            // moved by hand since the last frame: from now on it is kept where it was put
            if (Vector3.DistanceSquared(camera, placed) > 0.0001f)
                offset = camera - last;
            if (position != last || camera != placed)
            {
                placed = KeepInSight(KeepAboveGround(position + offset, position.Z), position);
                gameContext.CameraManager.Relocate(placed);
            }
        }
        followed = position;
    }
}
