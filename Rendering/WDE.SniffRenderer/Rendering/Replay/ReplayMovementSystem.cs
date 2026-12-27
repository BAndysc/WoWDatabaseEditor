using TheEngine.ECS;
using TheMaths;
using WDE.MpqReader.DBC;
using WDE.MpqReader.Structures;

namespace WDE.SniffRenderer.Rendering;

public struct ReplayPlacement : IComponentData
{
    /// <summary>Position and orientation the server has at the time of the replay</summary>
    public Vector4 Place;
    /// <summary>The place the model was given last (NaN = none): placing it again would only redo its bounds</summary>
    public Vector4 PlacedAt;
    public bool Moving;
    /// <summary>In yards per second, 0 = not known</summary>
    public float Speed;
    /// <summary>The model was on a vehicle, which could have tilted it</summary>
    public bool Tilted;
    /// <summary>The size which the unit was given last, 0 = the one of its template</summary>
    public float Scale;
    /// <summary>How the ground lies under a vehicle (zero = not known or not near), and where that was looked at:
    /// it is asked again only after the vehicle went on a bit, to look costs a few rays through the world</summary>
    public Vector3 GroundNormal;
    public Vector3 GroundAt;
    public bool GroundLooked;

    public static readonly Vector4 Nowhere = new(float.NaN);

    public static ReplayPlacement Create() => new() { PlacedAt = Nowhere };
}

/// <summary>Moves the units which go on their own, <see cref="ReplayVehicleSystem"/> has the others.</summary>
public sealed class ReplayMovementSystem
{
    private const float MinSpeed = 0.1f;
    // the movement of the player is only a changing position; after a jump the time just before says if it moves
    private const long LookBackMs = 300;
    private const float MinDistance = 0.05f;

    // how far to the sides the ground is looked at to tell how it leans, and the steepest a vehicle leans with it
    private const float SlopeProbe = 1.5f;
    private const float MaxSlope = 1.2f;
    private const float MaxGroundDifference = 6;
    // a vehicle has to go this far before the ground under it is looked at again, and to be this near to who looks
    private const float GroundStep = 1;
    private const float LeanDistance = 120;

    private readonly ReplayScene scene;
    private readonly WDE.MapRenderer.Managers.IGameContext gameContext;

    public ReplayMovementSystem(ReplayScene scene, WDE.MapRenderer.Managers.IGameContext gameContext)
    {
        this.scene = scene;
        this.gameContext = gameContext;
    }

    /// <summary>How a vehicle with wheels or legs stands on the ground at a place: turned as it faces and leaned as
    /// the ground does. Null where the ground is not known or not near (in the air, on a bridge of a building).</summary>
    private Quaternion? GetLeanOnGround(ref ReplayPlacement placement, Vector4 place)
    {
        // far from the one who looks nobody sees how a wagon leans
        if (Vector3.DistanceSquared(place.XYZ(), gameContext.CameraManager.Position) > LeanDistance * LeanDistance)
            return null;
        if (!placement.GroundLooked || Vector3.DistanceSquared(place.XYZ(), placement.GroundAt) > GroundStep * GroundStep)
        {
            placement.GroundAt = place.XYZ();
            placement.GroundNormal = FindGroundNormal(place);
            // no ground (its tile may still load): asked again the next time it moves, however little
            placement.GroundLooked = placement.GroundNormal != default;
        }
        var normal = placement.GroundNormal;
        if (normal == default)
            return null;
        var facing = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, place.W);
        var axis = Vector3.Cross(Vector3.UnitZ, normal);
        float length = axis.Length();
        if (length < 0.0001f)
            return facing;
        var lean = Quaternion.CreateFromAxisAngle(axis / length, MathF.Asin(Math.Clamp(length, 0, 1)));
        return Quaternion.Concatenate(facing, lean); // first turned, then leaned
    }

    // zero where the ground is not known or not near
    private Vector3 FindGroundNormal(Vector4 place)
    {
        var chunks = gameContext.ChunkManager;
        if (chunks.HeightAtPosition(place.X, place.Y, place.Z) is not { } here || MathF.Abs(here - place.Z) > MaxGroundDifference ||
            chunks.HeightAtPosition(place.X + SlopeProbe, place.Y, place.Z) is not { } east ||
            chunks.HeightAtPosition(place.X, place.Y + SlopeProbe, place.Z) is not { } north)
            return default;
        float slopeX = Math.Clamp((east - here) / SlopeProbe, -MaxSlope, MaxSlope);
        float slopeY = Math.Clamp((north - here) / SlopeProbe, -MaxSlope, MaxSlope);
        return Vector3.Normalize(new Vector3(-slopeX, -slopeY, 1));
    }

    // somebody who stands in the same place is not looked at: there is no way to them
    private const float MinDistanceToTurn = 0.1f;

    public unsafe void Update(in ReplayClock clock, ReplayVehicleSystem vehicles)
    {
        foreach (var index in scene.Units)
        {
            var obj = scene.GetObject(index);
            var unit = scene.GetUnit(index);
            ref var placement = ref scene.Get<ReplayPlacement>(index);
            ref readonly var ride = ref scene.Get<ReplayRide>(index);

            var scale = obj.Scale.GetValueAt(clock.Time);
            if (scale > 0 && scale != placement.Scale)
            {
                unit.ObjectScale = scale;
                placement.Scale = scale;
            }

            var place = scene.GetPlaceAt(obj, clock.Time);
            placement.Speed = obj.MoveSpeed.GetValueAt(clock.Time);
            if (ride.Riding || ride.Changing)
                placement.Moving = false; // it is carried
            else if (placement.Speed > MinSpeed)
                placement.Moving = true;
            else
            {
                // Against where it was a moment ago, not in the last frame: what a player drives (a wagon, a
                // mount) has its place from their packets, a few in a second, and between two frames it often
                // doesn't change - it "stopped" and "went" many times a second and its wheels never turned.
                long since = Math.Min(LookBackMs, clock.Time);
                // where it is told from: on a ship which sails somebody who stands doesn't move
                float moved = since > 0 && obj.Transport.GetValueAt(clock.Time) == obj.Transport.GetValueAt(clock.Time - since)
                    ? Vector3.Distance(obj.Position.GetValueAt(clock.Time), obj.Position.GetValueAt(clock.Time - since))
                    : 0;
                placement.Moving = moved > MinDistance;
                if (placement.Moving)
                    placement.Speed = moved * 1000 / since;
            }
            // A creature which stands and has somebody as its target looks at them: the game turns it on its own, the
            // server says nothing about it. Players turn themselves and say so.
            if (!placement.Moving && !ride.Riding && !ride.Changing && !ReplayScene.IsPlayer(scene.GetGuid(index)) &&
                !obj.IsDead.GetValueAt(clock.Time))
            {
                var aimed = obj.Target.GetValueAt(clock.Time);
                if (!ReplayScene.IsNobody(aimed) && scene.Replay.AllObjects.TryGetValue(aimed, out var target) &&
                    target.ExistsAt(clock.Time) && scene.IsPlaced(target, clock.Time))
                {
                    var there = scene.GetPlaceAt(target, clock.Time);
                    float aheadX = there.X - place.X, aheadY = there.Y - place.Y;
                    if (aheadX * aheadX + aheadY * aheadY > MinDistanceToTurn * MinDistanceToTurn)
                        place.W = MathF.Atan2(aheadY, aheadX);
                }
            }
            placement.Place = place;

            if (ride.IsPlacedByVehicle)
            {
                placement.PlacedAt = ReplayPlacement.Nowhere;
                placement.Tilted = true;
            }
            else if (place != placement.PlacedAt)
            {
                if (placement.Tilted)
                {
                    placement.Tilted = false;
                    unit.LocalToWorld = Matrix.CreateScale(unit.BaseScale);
                }
                // a vehicle stands on the ground as the ground lies, and what rides it leans with it
                if (obj.VehicleId.GetValueAt(clock.Time) != 0 && !obj.IsFlying.GetValueAt(clock.Time) && GetLeanOnGround(ref placement, place) is { } lean)
                {
                    unit.LocalToWorld = Utilities.TRS(place.XYZ(), lean, unit.BaseScale * Vector3.One);
                    placement.Tilted = true;
                }
                else
                {
                    unit.Position = place.XYZ();
                    unit.Orientation = place.W;
                }
                placement.PlacedAt = place;
            }

            var seat = ride.Changing ? null : vehicles.GetSeat(ride.Seat);
            scene.Show(index, (seat == null || !seat->Flags.HasFlagFast(VehicleSeatFlags.HidePassenger)) &&
                              (obj.Transport.Count <= 1 || scene.IsPlaced(obj, clock.Time)));
        }
    }
}
