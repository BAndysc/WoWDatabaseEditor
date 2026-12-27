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
    private const long LookBackMs = 100;
    private const float MinDistance = 0.01f;

    private readonly ReplayScene scene;

    public ReplayMovementSystem(ReplayScene scene)
    {
        this.scene = scene;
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
                var before = clock.Steady && clock.TimeChanged && !float.IsNaN(placement.PlacedAt.X)
                    ? placement.PlacedAt.XYZ()
                    : obj.Position.GetValueAt(Math.Max(0, clock.Time - LookBackMs));
                placement.Moving = Vector3.Distance(place.XYZ(), before) > MinDistance;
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
                unit.Position = place.XYZ();
                unit.Orientation = place.W;
                placement.PlacedAt = place;
            }

            var seat = ride.Changing ? null : vehicles.GetSeat(ride.Seat);
            scene.Show(index, seat == null || !seat->Flags.HasFlagFast(VehicleSeatFlags.HidePassenger));
        }
    }
}
