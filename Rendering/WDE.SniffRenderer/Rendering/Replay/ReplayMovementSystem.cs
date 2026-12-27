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

    private readonly ReplayScene scene;
    private readonly WDE.MapRenderer.Managers.IGameContext gameContext;

    public ReplayMovementSystem(ReplayScene scene, WDE.MapRenderer.Managers.IGameContext gameContext)
    {
        this.scene = scene;
        this.gameContext = gameContext;
    }

    /// <summary>How a vehicle with wheels or legs stands on the ground at a place: turned as it faces and leaned as
    /// the ground does. Null where the ground is not known or not near (in the air, on a bridge of a building).</summary>
    private Quaternion? GetLeanOnGround(Vector4 place)
    {
        var chunks = gameContext.ChunkManager;
        float? Height(float dx, float dy) => chunks.HeightAtPosition(place.X + dx, place.Y + dy, place.Z);
        if (Height(0, 0) is not { } here || MathF.Abs(here - place.Z) > MaxGroundDifference ||
            Height(SlopeProbe, 0) is not { } east || Height(-SlopeProbe, 0) is not { } west ||
            Height(0, SlopeProbe) is not { } north || Height(0, -SlopeProbe) is not { } south)
            return null;
        float slopeX = Math.Clamp((east - west) / (2 * SlopeProbe), -MaxSlope, MaxSlope);
        float slopeY = Math.Clamp((north - south) / (2 * SlopeProbe), -MaxSlope, MaxSlope);
        var normal = Vector3.Normalize(new Vector3(-slopeX, -slopeY, 1));
        var facing = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, place.W);
        var axis = Vector3.Cross(Vector3.UnitZ, normal);
        float length = axis.Length();
        if (length < 0.0001f)
            return facing;
        var lean = Quaternion.CreateFromAxisAngle(axis / length, MathF.Asin(Math.Clamp(length, 0, 1)));
        return Quaternion.Concatenate(facing, lean); // first turned, then leaned
    }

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
                float moved = since > 0 ? Vector3.Distance(place.XYZ(), obj.Position.GetValueAt(clock.Time - since)) : 0;
                placement.Moving = moved > MinDistance;
                if (placement.Moving)
                    placement.Speed = moved * 1000 / since;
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
                if (obj.VehicleId.GetValueAt(clock.Time) != 0 && !obj.IsFlying.GetValueAt(clock.Time) && GetLeanOnGround(place) is { } lean)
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
            scene.Show(index, seat == null || !seat->Flags.HasFlagFast(VehicleSeatFlags.HidePassenger));
        }
    }
}
