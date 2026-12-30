using TheEngine.Components;
using TheEngine.ECS;
using TheEngine.Utils;
using TheMaths;
using WDE.MapRenderer.Managers;
using WDE.MapRenderer.Managers.Entities;
using WDE.MpqReader.DBC;
using WDE.MpqReader.Structures;
using WDE.PacketViewer.Utils;
using WowPacketParser.Proto;

namespace WDE.SniffRenderer.Rendering;

/// <summary>Is the unit on a vehicle, or is it getting on or off one</summary>
public struct ReplayRide : IComponentData
{
    /// <summary>A seat, or a place on the ground when there is no vehicle.</summary>
    public struct Seating
    {
        public bool OnVehicle;
        public int Vehicle; // -1 when the sniff doesn't have it
        public int Seat;
        public float Facing;
        /// <summary>Where the server has it, used when the seat is not known</summary>
        public Vector4 Place;
    }

    public bool Riding;
    /// <summary>On its way to a seat or off it</summary>
    public bool Changing;
    /// <summary>Id of the seat it has, -1 = none</summary>
    public int Seat;
    /// <summary>The last time it got on or off a vehicle (-1 = not lately) and which seat it was</summary>
    public long ChangeTime;
    public int ChangingSeat;
    /// <summary>How far the change is, and what has been animated already</summary>
    public VehicleSeatTransition.Phase Phase, AnimatedPhase;
    /// <summary>What the passengers make it play, -1 = nothing</summary>
    public int RiddenAnimation;
    public Seating To, From;
    public int PlacedInFrame;

    public readonly bool HasChange => ChangeTime >= 0;
    public readonly bool IsPlacedByVehicle => Riding || HasChange;

    public static ReplayRide Create() => new() { Seat = -1, ChangeTime = -1, ChangingSeat = -1, RiddenAnimation = -1 };
}

/// <summary>Finds who sits where, and keeps the passengers on their seats.</summary>
public sealed unsafe class ReplayVehicleSystem
{
    private readonly ReplayScene scene;
    private readonly DbcManager dbcManager;
    private readonly List<int> riders = new();
    private int frame;

    public ReplayVehicleSystem(ReplayScene scene, DbcManager dbcManager)
    {
        this.scene = scene;
        this.dbcManager = dbcManager;
    }

    /// <summary>null when the client doesn't know it</summary>
    public VehicleSeat* GetSeat(int seatId)
    {
        return seatId >= 0 && dbcManager.VehicleSeatStore.TryGetValue(seatId, out var seat) ? seat : null;
    }

    public void Update(in ReplayClock clock)
    {
        riders.Clear();
        foreach (var index in scene.Units)
            scene.Get<ReplayRide>(index).RiddenAnimation = -1;

        foreach (var index in scene.Units)
        {
            var obj = scene.GetObject(index);
            ref var ride = ref scene.Get<ReplayRide>(index);
            var current = obj.Vehicle.GetValueAt(clock.Time);
            ride.Riding = !current.Vehicle.IsEmpty();
            ride.Seat = ride.Riding ? FindSeat(current.Vehicle, current.Seat, clock.Time) : -1;

            var change = FindChange(obj, clock.Time);
            var changeTime = -1L;
            if (change is { } found)
            {
                // the seat it gets on, or off when it goes to the ground
                ride.ChangingSeat = ride.Riding ? ride.Seat : FindSeat(found.From.Vehicle, found.From.Seat, clock.Time);
                if (GetSeat(ride.ChangingSeat) != null)
                    changeTime = found.Time;
            }
            if (ride.ChangeTime != changeTime)
            {
                ride.ChangeTime = changeTime;
                // PlaceRider says how far it is
                ride.Phase = ride.AnimatedPhase = VehicleSeatTransition.Phase.Waiting;
            }
            ride.Changing = ride.HasChange && ride.Phase != VehicleSeatTransition.Phase.Done;

            if (ride.IsPlacedByVehicle)
            {
                riders.Add(index);
                ride.To = GetSeating(current, scene.GetPlaceAt(obj, clock.Time), clock.Time);
                if (ride.HasChange)
                    ride.From = GetSeating(change!.Value.From, GetGroundPlace(obj, changeTime), clock.Time);
            }

            var seat = GetSeat(ride.Seat);
            if (seat != null && seat->Flags.HasFlagFast(VehicleSeatFlags.HasVehicleRideAnimation) && seat->VehicleRideAnimationLoop >= 0)
            {
                var vehicle = scene.IndexOf(current.Vehicle);
                if (scene.GetPresentUnit(vehicle) != null)
                    scene.Get<ReplayRide>(vehicle).RiddenAnimation = seat->VehicleRideAnimationLoop;
            }
        }
    }

    /// <summary>Every frame, also when paused: passengers follow the animation of their vehicle.</summary>
    public void PlaceRiders(long time)
    {
        frame++;
        foreach (var index in riders)
            PlaceRider(index, time);
    }

    private void PlaceRider(int index, long time)
    {
        ref var ride = ref scene.Get<ReplayRide>(index);
        if (ride.PlacedInFrame == frame)
            return;
        ride.PlacedInFrame = frame;
        var passenger = scene.GetUnit(index);

        TryGetPlace(in ride.To, passenger, time, out var place);
        if (ride.HasChange)
        {
            // the seat which is got off does not matter to somebody who changes to another one
            bool entering = ride.Riding;
            var seat = GetSeat(entering ? ride.To.Seat : ride.From.Seat);
            ride.Phase = VehicleSeatTransition.Phase.Done;
            if (TryGetPlace(in ride.From, passenger, time, out var from) && seat != null)
            {
                var distance = Vector3.Distance(from.Translation, place.Translation);
                if (distance < VehicleSeatTransition.MaxDistance)
                {
                    var jump = entering ? seat->Enter : seat->Exit;
                    var seconds = (time - ride.ChangeTime) / 1000f;
                    ride.Phase = VehicleSeatTransition.GetPhase(in jump, distance, seconds);
                    place = VehicleSeatTransition.Compute(in jump,
                        seat->Flags.HasFlagFast(entering ? VehicleSeatFlags.EnterEaseIn : VehicleSeatFlags.ExitEaseIn),
                        seat->Flags.HasFlagFast(entering ? VehicleSeatFlags.EnterEaseOut : VehicleSeatFlags.ExitEaseOut),
                        in from, in place, seconds);
                }
            }
        }
        passenger.LocalToWorld = place;
    }

    /// <returns>false when the seat can't be found and the place of the server is used instead</returns>
    private bool TryGetPlace(in ReplayRide.Seating seating, CreatureInstance passenger, long time, out Matrix result)
    {
        if (seating.OnVehicle && scene.GetPresentUnit(seating.Vehicle) is { } vehicle && GetSeat(seating.Seat) is var seat && seat != null)
        {
            // a vehicle can ride another one
            if (scene.Get<ReplayRide>(seating.Vehicle).IsPlacedByVehicle)
                PlaceRider(seating.Vehicle, time);
            result = VehicleSeatPlacement.Compute(in *seat, vehicle, passenger, seating.Facing);
            return true;
        }
        result = Utilities.TRS(seating.Place.XYZ(), Quaternion.CreateFromAxisAngle(Vector3.UnitZ, seating.Place.W), passenger.BaseScale * Vector3.One);
        return !seating.OnVehicle;
    }

    /// <summary>How somebody who is thrown off a vehicle flies is told by its seat. null = it doesn't fly: it was put there</summary>
    public SniffJump? Complete(in SniffJump jump)
    {
        if (jump.Vehicle.IsEmpty())
            return jump;
        var seat = GetSeat(FindSeat(jump.Vehicle, jump.Seat, jump.Start));
        float distance = Vector3.Distance(jump.From, jump.To);
        if (seat == null || distance >= VehicleSeatTransition.MaxDistance)
            return null;
        var exit = seat->Exit;
        float seconds = VehicleSeatTransition.GetDuration(in exit, distance);
        return jump with
        {
            Start = jump.Start + (long)(VehicleSeatTransition.GetDelay(in exit) * 1000),
            Seconds = seconds,
            Height = VehicleSeatTransition.GetArcHeight(in exit, seconds)
        };
    }

    private int FindSeat(UniversalGuid vehicle, int seat, long time)
    {
        var index = scene.IndexOf(vehicle);
        return index >= 0 && dbcManager.VehicleStore.TryGetValue((int)scene.GetObject(index).VehicleId.GetValueAt(time), out var template)
            ? template->GetSeatId(seat)
            : -1;
    }

    private ReplayRide.Seating GetSeating((UniversalGuid Vehicle, int Seat, Vector4 Offset) ride, Vector4 place, long time)
    {
        if (ride.Vehicle.IsEmpty())
            return new ReplayRide.Seating { Vehicle = -1, Seat = -1, Place = place };
        return new ReplayRide.Seating
        {
            OnVehicle = true,
            Vehicle = scene.IndexOf(ride.Vehicle),
            Seat = FindSeat(ride.Vehicle, ride.Seat, time),
            Facing = ride.Offset.W,
            Place = place
        };
    }

    private static Vector4 GetGroundPlace(SniffObject obj, long time)
    {
        int index = obj.Position.GetIndexAt(time);
        return new Vector4(index < 0 ? default : obj.Position.GetEntry(index).Value, obj.Orientation.GetValueAt(time));
    }

    private VehicleRideChange? FindChange(SniffObject obj, long time)
    {
        if (obj.Vehicle.Count < 2)
            return null;
        if (VehicleRideChange.Find(obj, time, (long)(VehicleSeatTransition.LongestTransition * 1000)) is not { } change)
            return null;
        // off a vehicle which is gone: there is nothing to jump from
        if (!change.From.Vehicle.IsEmpty() && !(scene.IndexOf(change.From.Vehicle) is >= 0 and var vehicle && scene.GetObject(vehicle).ExistsAt(time)))
            return null;
        return change;
    }
}
