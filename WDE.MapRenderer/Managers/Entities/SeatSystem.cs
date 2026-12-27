using TheEngine;
using Hexa.NET.ImGui;
using TheEngine.Components;
using TheEngine.ECS;
using TheEngine.Utils;
using WDE.MpqReader.DBC;
using WDE.MpqReader.Structures;

namespace WDE.MapRenderer.Managers.Entities;

/// <summary>A unit which sits on another one: it is kept on the seat, wherever the animation takes it.</summary>
public struct Seated : IComponentData
{
    public Entity Vehicle;
    /// <summary>Id of the seat in the client files</summary>
    public int SeatId;
    internal int PlacedInFrame;
}

/// <summary>Keeps units on the seats of their vehicles.</summary>
public sealed unsafe class SeatSystem
{
    private readonly IEntityManager entityManager;
    private readonly DbcManager dbcManager;
    private readonly AnimationSystem animationSystem;
    private readonly ModelEntitySystem modelEntities;
    private readonly Archetype archetype;
    private int frame;

    public SeatSystem(IEntityManager entityManager, DbcManager dbcManager, AnimationSystem animationSystem, ModelEntitySystem modelEntities, EntityInspector entityInspector)
    {
        this.entityManager = entityManager;
        this.dbcManager = dbcManager;
        this.animationSystem = animationSystem;
        this.modelEntities = modelEntities;
        archetype = entityManager.NewArchetype()
            .WithComponentData<LocalToWorld>()
            .WithComponentData<Unit>()
            .WithComponentData<Seated>();
        entityInspector.RegisterInspectorDrawer(new SeatedInspector());
    }

    /// <summary>Puts the unit on a seat for good.</summary>
    /// <param name="rider">who sits down, already below the vehicle in the tree of the scene</param>
    /// <param name="vehicle">the unit it sits on, it has to go away after the rider</param>
    /// <param name="vehicleId">what kind of vehicle that is</param>
    /// <param name="seat">number of the seat of the vehicle</param>
    /// <returns>false when the client does not know the seat</returns>
    public bool Sit(Entity rider, Entity vehicle, uint vehicleId, int seat)
    {
        if (!dbcManager.VehicleStore.TryGetValue((int)vehicleId, out var template) ||
            !dbcManager.VehicleSeatStore.TryGetValue(template->GetSeatId(seat), out var data))
            return false;

        entityManager.AddComponent(rider, new Seated { Vehicle = vehicle, SeatId = data->Id });
        if (data->Flags.HasFlagFast(VehicleSeatFlags.HasRideAnimation) && data->RideAnimationLoop >= 0)
            animationSystem.Play(entityManager.GetManagedComponent<M2AnimationComponentData>(rider), (M2AnimationType)data->RideAnimationLoop);
        if (data->Flags.HasFlagFast(VehicleSeatFlags.HasVehicleRideAnimation) && data->VehicleRideAnimationLoop >= 0)
            animationSystem.Play(entityManager.GetManagedComponent<M2AnimationComponentData>(vehicle), (M2AnimationType)data->VehicleRideAnimationLoop);
        // somebody inside of a tank
        if (data->Flags.HasFlagFast(VehicleSeatFlags.HidePassenger))
            modelEntities.SetPartHidden(rider, true);
        return true;
    }

    /// <summary>After everything which moves and animates the vehicles.</summary>
    public void Update()
    {
        frame++;
        var chunks = entityManager.ArchetypeIterator(archetype);
        while (chunks.MoveNext())
        {
            var chunk = chunks.Current;
            var seated = chunk.DataAccess<Seated>();
            for (int i = 0; i < chunk.Length; ++i)
                Place(chunk[i], ref seated[i]);
        }
    }

    private void Place(Entity rider, ref Seated seated)
    {
        if (seated.PlacedInFrame == frame)
            return;
        var vehicle = seated.Vehicle;
        if (!entityManager.Exist(vehicle))
            return;
        // where nobody sees it, it is enough that it is about there
        if (seated.PlacedInFrame != 0 && !entityManager.GetComponent<RenderEnabledBit>(vehicle) && !entityManager.GetComponent<RenderEnabledBit>(rider))
            return;
        seated.PlacedInFrame = frame;
        // a vehicle can ride another one
        if (entityManager.HasComponent<Seated>(vehicle))
            Place(vehicle, ref entityManager.GetComponent<Seated>(vehicle));

        if (!dbcManager.VehicleSeatStore.TryGetValue(seated.SeatId, out var seat))
            return;
        ref var transform = ref entityManager.GetComponent<LocalToWorld>(rider);
        transform.Matrix = VehicleSeatPlacement.ComputeOnModel(in *seat,
            entityManager.GetComponent<LocalToWorld>(vehicle).Matrix, entityManager.GetManagedComponent<M2AnimationComponentData>(vehicle),
            entityManager.GetManagedComponent<M2AnimationComponentData>(rider).Model, entityManager.GetComponent<Unit>(rider).BaseScale, 0);
        rider.SetDirtyPosition(entityManager);
    }
}

public sealed class SeatedInspector : IRefInspectorDrawer<Seated>
{
    public void Draw(Entity entity, ref Seated seated)
    {
        ImGuiEx.Text($"Seat id: {seated.SeatId}");
    }
}
