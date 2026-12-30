using TheEngine.PhysicsSystem;
using TheMaths;
using WDE.MapRenderer.Managers;
using WDE.MapRenderer.Managers.Entities;
using WDE.Module.Attributes;
using WDE.PacketViewer.Utils;
using WowPacketParser.Proto;

namespace WDE.SniffRenderer.Rendering;

/// <summary>Which of the replays the camera goes with.</summary>
[AutoRegister]
[SingleInstance]
public sealed class ReplayCameraOwner
{
    public ReplayCamera? Current { get; set; }
}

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

    // The place of the player comes from its packets, a few in a second, each with another speed: the camera goes
    // after a point which goes after the player, and gets there in about this long (seconds)
    private const float FollowTime = 0.3f;
    private const float MaxBehind = 4;
    // a wall brings the camera nearer at once (or it would look through it); it goes back out and down slowly
    private const float EaseOutTime = 0.6f;
    // the ground lifts the camera a bit late, it is kept higher over it than this
    private const float MaxLateLift = 0.6f;
    private const float LiftTime = 0.15f;

    // Somebody on something big (a siege engine, a dragon) is looked at from further away, or the camera would be
    // inside it: the usual distance is right for what is this big (the radius which its model collides with), and it grows with it
    private const float SizeForDistance = 2.5f;
    private const float MaxFar = 5;
    // by how much the distance is longer now
    private float far = 1;

    private readonly ReplayScene scene;
    private readonly IGameContext gameContext;
    /// <summary>The camera goes with the player while the replay plays</summary>
    public bool FollowsPlayer;

    /// <summary>Does the camera follow the player of another replay?</summary>
    public bool IsLeftToAnother => owner.Current is { FollowsPlayer: true } other && other != this;
    // where the player was when the camera went with it the last time
    private Vector3? followed;
    // where the camera is kept from the player, and where it was put: nearer than the first when a wall is in the way
    private Vector3 offset;
    private Vector3 placed;
    // the point which the camera goes with, how much the ground lifts the camera and how much of its distance a
    // wall leaves it
    private Vector3 smoothed;
    private float lift;
    private float reach = 1;
    // what was found the last time the ground and the way to the player were looked at, and where that was
    private const float LookStep = 0.2f;
    private bool groundLooked, sightLooked;
    private Vector3 groundLookedAt, sightLookedFrom, sightLookedAt;
    private float? ground;
    private float freeSight;

    private readonly ReplayCameraOwner owner;
    private bool wasFollowing;

    public ReplayCamera(ReplayScene scene, IGameContext gameContext, ReplayCameraOwner owner)
    {
        this.owner = owner;
        this.scene = scene;
        this.gameContext = gameContext;
    }

    /// <summary>There is one camera: when another replay begins to follow its player, this one stops.</summary>
    private void TakeTurns()
    {
        if (FollowsPlayer && !wasFollowing)
            owner.Current = this;
        else if (FollowsPlayer && owner.Current != this)
            FollowsPlayer = false;
        wasFollowing = FollowsPlayer;
    }

    /// <summary>null when the sniff doesn't have the player</summary>
    public Vector4? PlayerPlace => scene.Replay.AllObjects.TryGetValue(scene.Replay.PlayerGuid, out var player) &&
                                   (player.Transport.Count <= 1 || scene.IsPlaced(player, scene.Clock.Time))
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
                unit.Position.Count == 0 || !unit.ExistsAt(time) || unit.Transport.Count > 1 && !scene.IsPlaced(unit, time))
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

    /// <summary>By how much the camera is to be further away than usual: the biggest of the player, its mount and
    /// what carries it says it.</summary>
    private float GetFar()
    {
        if (!scene.Replay.AllObjects.TryGetValue(scene.Replay.PlayerGuid, out var obj))
            return 1;
        long time = scene.Clock.Time;
        float size = 0;
        var guid = scene.Replay.PlayerGuid;
        for (int depth = 0; depth < 5; ++depth)
        {
            if (scene.GetShownUnit(guid) is { } unit)
            {
                if (unit.Model is { } model)
                    size = MathF.Max(size, model.collision_sphere_radius * unit.BaseScale);
                if (unit.Mount is { } mount)
                    size = MathF.Max(size, mount.model.collision_sphere_radius * mount.scale);
            }
            guid = obj.Vehicle.GetValueAt(time).Vehicle;
            if (guid.IsEmpty() || !scene.Replay.AllObjects.TryGetValue(guid, out obj))
                break;
        }
        return size > SizeForDistance ? MathF.Min(size / SizeForDistance, MaxFar) : 1; // (also when the size is no number)
    }

    /// <summary>How much higher the camera has to be: one which goes down a slope with the player would end under
    /// the ground.</summary>
    private float GetLift(Vector3 camera, float playerHeight)
    {
        // to look at the ground costs rays through the world: it is asked again only after the camera went on a bit
        if (!groundLooked || Vector3.DistanceSquared(camera, groundLookedAt) > LookStep * LookStep)
        {
            groundLooked = true;
            groundLookedAt = camera;
            // the floor which the player is on, not a ceiling over it or another floor far below
            ground = gameContext.ChunkManager.HeightAtPosition(camera.X, camera.Y, playerHeight) is { } found &&
                     MathF.Abs(found - playerHeight) < MaxGroundDifference ? found : null;
        }
        return ground is { } height && camera.Z < height + MinHeightOverGround ? height + MinHeightOverGround - camera.Z : 0;
    }

    /// <summary>How much of its distance the camera can keep: behind a wall it sees nothing of the player, it comes
    /// closer, to the near side of the wall.</summary>
    private float GetReach(Vector3 camera, Vector3 eyes)
    {
        var toCamera = camera - eyes;
        float distance = toCamera.Length();
        if (distance < MinDistance)
            return 1;
        if (!sightLooked || Vector3.DistanceSquared(camera, sightLookedFrom) > LookStep * LookStep ||
            Vector3.DistanceSquared(eyes, sightLookedAt) > LookStep * LookStep)
        {
            sightLooked = true;
            sightLookedFrom = camera;
            sightLookedAt = eyes;
            freeSight = gameContext.RaycastSystem.Raycast(new Ray(eyes, toCamera / distance), null, false, Collisions.COLLISION_MASK_STATIC) is { } hit
                ? Vector3.Distance(hit.Item2, eyes) - WallMargin
                : float.MaxValue;
        }
        return freeSight < distance ? MathF.Max(freeSight, MinDistance) / distance : 1;
    }

    // how much of the way to where it should be something goes in a frame
    private static float Share(float seconds, float time) => 1 - MathF.Exp(-seconds / time);

    /// <summary>The camera goes along with the player and keeps looking the way it was turned.</summary>
    public void Update(float deltaMs)
    {
        TakeTurns();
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
            smoothed = position;
            lift = 0;
            reach = 1;
            far = 1;
            groundLooked = sightLooked = false;
        }
        else
        {
            // moved by hand since the last frame: from now on it is kept where it was put
            if (Vector3.DistanceSquared(camera, placed) > 0.0001f)
            {
                offset = (camera - smoothed) / far;
                lift = 0;
                reach = 1;
            }
            float seconds = Math.Clamp(deltaMs / 1000, 0, 0.1f);
            far += (GetFar() - far) * Share(seconds, EaseOutTime);
            smoothed += (position - smoothed) * Share(seconds, FollowTime);
            // somebody fast would leave the camera far behind
            var behind = smoothed - position;
            if (behind.LengthSquared() > MaxBehind * MaxBehind)
                smoothed = position + Vector3.Normalize(behind) * MaxBehind;

            var wanted = smoothed + offset * far;
            float neededLift = GetLift(wanted, smoothed.Z);
            lift += (neededLift - lift) * Share(seconds, neededLift > lift ? LiftTime : EaseOutTime);
            lift = MathF.Max(lift, neededLift - MaxLateLift);
            wanted.Z += lift;

            var eyes = smoothed + new Vector3(0, 0, LookAtHeight);
            float free = GetReach(wanted, eyes);
            reach = free < reach ? free : reach + (free - reach) * Share(seconds, EaseOutTime);
            placed = eyes + (wanted - eyes) * reach;
            if (placed != camera)
                gameContext.CameraManager.Relocate(placed);
        }
        followed = position;
    }
}
