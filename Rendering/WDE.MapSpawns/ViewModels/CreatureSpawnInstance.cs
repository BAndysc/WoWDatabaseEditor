using WDE.Common.Database;
using WDE.Common.Utils;
using WDE.MapRenderer.Managers.Entities;
using WDE.MapRenderer.StaticData;
using WDE.MapSpawns.Models;

namespace WDE.MapSpawns.ViewModels;

public class CreatureSpawnInstance : SpawnInstance
{
    public ICreatureTemplate CreatureTemplate { get; }
    private readonly ICreature data;
    public ICreature Data => data;
    public override uint Guid => data.Guid;
    public override uint Entry => data.Entry;
    public override Vector3 Position => new Vector3(data.X, data.Y, data.Z);
    public override (int, int) Chunk => new Vector3(data.X, data.Y, data.Z).WoWPositionToChunk();
    public sealed override string Header { get; protected set; }
    public override WorldObjectInstance? WorldObject => Creature;
    public CreatureInstance? Creature { get; set; }
    public float Orientation => data.O;
    public MovementType MovementType => data.MovementType;
    public List<IGameEventCreature>? GameEvents { get; set; }
    public IBaseCreatureAddon? Addon { get; set; }
    public CreatureAuras Auras { get; set; } = CreatureAuras.None;
    /// <summary>Of its auras, null = they show nothing</summary>
    public IDisposable? AuraEffects { get; set; }
    public IBaseEquipmentTemplate? Equipment { get; set; }
    /// <summary>Who comes together with it and sits on it</summary>
    public IReadOnlyList<VehicleRider>? Riders { get; set; }
    /// <summary>The riders which are in the world, also riders of riders</summary>
    public List<CreatureInstance> RiderInstances { get; } = new();

    public CreatureSpawnInstance(ICreature data, ICreatureTemplate creatureTemplate)
    {
        CreatureTemplate = creatureTemplate;
        this.data = data;
        Header = data.Guid.ToString();
        UpdatePhase();
    }
    
    protected override (uint? mask, SmallReadOnlyList<int>? ids, int? group) StoredPhase => (data.PhaseMask, data.PhaseId, data.PhaseGroup);

    public override void Dispose()
    {
        AuraEffects?.Dispose();
        AuraEffects = null;
        // riders before what they sit on
        for (int i = RiderInstances.Count - 1; i >= 0; --i)
            RiderInstances[i].Dispose();
        RiderInstances.Clear();
        WorldObject?.Dispose();
        Creature = null;
    }

    public override bool IsVisibleInEvents(IGameEventService eventService)
    {
        if (GameEvents == null || GameEvents.Count == 0)
            return true;

        foreach (var @event in GameEvents)
        {
            if (@event.Mode == GameEventSpawnMode.SpawnOnEvent)
            {
                if (eventService.IsEventActive(@event.ActualEventEntry))
                    return true;
            }
            else if (@event.Mode == GameEventSpawnMode.RemoveOnEvent)
            {
                if (eventService.IsEventActive(@event.ActualEventEntry))
                    return false;
            }
        }

        return GameEvents[0].Mode != GameEventSpawnMode.SpawnOnEvent;
    }

    public override string ToString() => Header;
}