using TheEngine.ECS;
using TheMaths;
using WDE.MapRenderer.Managers.Entities;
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
    /// <summary>Where it goes as it looks</summary>
    public MoveDirection Direction;
    /// <summary>How far the body is turned to the left from where the unit looks, so that the legs go where it goes</summary>
    public float BodyTurn;
    /// <summary>Turns while it stands: 1 = to the left, -1 = to the right, 0 = it doesn't</summary>
    public int Turning;
    /// <summary>Until when it still counts as turning, and where it looked before</summary>
    public long TurningUntil;
    public float Facing;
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
    /// the ground does. Null where the ground is not known or not near (in the air, on a bridge of a building), and for
    /// models which always stand upright: also a man who holds somebody is a vehicle.</summary>
    private Quaternion? GetLeanOnGround(CreatureInstance unit, ref ReplayPlacement placement, Vector4 place)
    {
        var leans = ((unit.Mount?.model ?? unit.Model)?.global_flags ?? 0) & (M2Flags.FLAG_TILT_X | M2Flags.FLAG_TILT_Y);
        if (leans == 0)
            return null;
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
        // a horse leans only forwards and backwards, a wagon also to the sides
        var (sin, cos) = MathF.SinCos(place.W);
        if ((leans & M2Flags.FLAG_TILT_Y) == 0)
            normal = WithoutLean(normal, new Vector3(-sin, cos, 0));
        if ((leans & M2Flags.FLAG_TILT_X) == 0)
            normal = WithoutLean(normal, new Vector3(cos, sin, 0));
        var facing = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, place.W);
        var axis = Vector3.Cross(Vector3.UnitZ, normal);
        float length = axis.Length();
        if (length < 0.0001f)
            return facing;
        var lean = Quaternion.CreateFromAxisAngle(axis / length, MathF.Asin(Math.Clamp(length, 0, 1)));
        return Quaternion.Concatenate(facing, lean); // first turned, then leaned
    }

    private static Vector3 WithoutLean(Vector3 normal, Vector3 direction) =>
        Vector3.Normalize(normal - direction * Vector3.Dot(normal, direction));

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

    // how fast the body turns to where the legs go (it is nearly there after three times this long)
    private const float BodyTurnMs = 80;
    // slower than this (radians in a second) nobody moves the feet to turn
    private const float MinTurnSpeed = 0.4f;
    // where somebody looks comes a few times in a second: between two of them they still turn
    private const long KeepTurningMs = 250;

    // sideways on the ground the whole body turns to where it goes, and only the back and the head look ahead
    private void UpdateBodyTurn(int index, SniffObject obj, CreatureInstance unit, ref ReplayPlacement placement, in ReplayRide ride, in ReplayClock clock)
    {
        float target = 0;
        if (placement.Moving && placement.Direction != MoveDirection.Forward && unit.CanTwist &&
            obj.VehicleId.GetValueAt(clock.Time) == 0 && !obj.IsDead.GetValueAt(clock.Time) &&
            !obj.IsSwimming.GetValueAt(clock.Time) && !obj.IsFlying.GetValueAt(clock.Time) && obj.AnimTier.GetValueAt(clock.Time) == 0 &&
            !(unit.Mount != null && scene.Get<ReplayAnimation>(index).Airborne))
            target = placement.Direction.GetBodyTurn();

        if (ride.IsPlacedByVehicle)
            placement.BodyTurn = 0;
        else if (!clock.Steady && clock.TimeChanged)
            placement.BodyTurn = target;
        else if (placement.BodyTurn != target)
        {
            placement.BodyTurn += (target - placement.BodyTurn) * (1 - MathF.Exp(-Math.Abs(clock.Time - clock.ShownTime) / BodyTurnMs));
            if (MathF.Abs(placement.BodyTurn - target) < 0.005f)
                placement.BodyTurn = target;
        }
        unit.LookAside(-placement.BodyTurn);
    }

    private static void UpdateTurning(SniffObject obj, ref ReplayPlacement placement, in ReplayRide ride, in ReplayClock clock)
    {
        // not where it looks in the world: a ship which turns doesn't make anybody move the feet
        float facing = obj.Orientation.GetValueAt(clock.Time);
        float turned = MoveDirections.AngleBetween(placement.Facing, facing);
        placement.Facing = facing;
        long passed = clock.Time - clock.ShownTime;
        if (!clock.Steady || placement.Moving || ride.IsPlacedByVehicle)
            placement.Turning = 0;
        else if (passed > 0 && MathF.Abs(turned) * 1000 / passed > MinTurnSpeed)
        {
            placement.Turning = MathF.Sign(turned);
            placement.TurningUntil = clock.Time + KeepTurningMs;
        }
        else if (clock.Time >= placement.TurningUntil)
            placement.Turning = 0;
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
            placement.Direction = obj.MoveDirection.GetValueAt(clock.Time);
            UpdateTurning(obj, ref placement, in ride, in clock);
            UpdateBodyTurn(index, obj, unit, ref placement, in ride, in clock);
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
            place.W += placement.BodyTurn;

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
                // a vehicle stands on the ground as the ground lies (when its model is made for it), and what rides it leans with it
                if (obj.VehicleId.GetValueAt(clock.Time) != 0 && !obj.IsFlying.GetValueAt(clock.Time) && GetLeanOnGround(unit, ref placement, place) is { } lean)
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
