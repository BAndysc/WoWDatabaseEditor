using System.Collections.ObjectModel;
using WDE.Common.Database;
using WDE.Common.Utils;
using WDE.MapRenderer.Managers;
using WDE.MapRenderer.StaticData;
using WDE.MapSpawns.Rendering;
using WDE.MapSpawns.ViewModels;
using WDE.Module.Attributes;
using WDE.QueryGenerators.Base;
using SpawnEntry = WDE.MapSpawns.ViewModels.SpawnEntry;

namespace WDE.MapSpawns.Models;

[UniqueProvider]
public interface ISpawnsContainer
{
    bool IsLoading { get; }
    int? LoadedMap { get; }
    void LoadMap(int mapId);
    PerChunkHolder<List<SpawnInstance>> SpawnsPerChunk { get; }
    FlatTreeList<SpawnEntry, SpawnInstance> Spawns { get; }
    void Clear();

    /// <summary>Adds a spawn that doesn't come from the DB map load (e.g. one placed this session) into
    /// the tree + per-chunk lists, so it behaves like any other spawn (selection, chunk unload, tree).</summary>
    void AddExternalSpawn(SpawnInstance instance, ICreatureTemplate? creatureTemplate, IGameObjectTemplate? gameObjectTemplate);
    /// <summary>Removes a spawn from the tree + per-chunk lists (does NOT dispose its world object).</summary>
    void RemoveExternalSpawn(SpawnInstance instance);
}

public class SpawnsContainer : ISpawnsContainer
{
    private readonly ICachedDatabaseProvider databaseProvider;
    // null = the core has no vehicles
    private readonly IVehicleAccessoryProvider? vehicleAccessories;
    public bool IsLoading { get; private set; }
    public int? LoadedMap { get; private set; }

    private ObservableCollection<SpawnEntry> entries = new();
    private PerChunkHolder<List<SpawnInstance>> spawnsPerChunk = new();
    public FlatTreeList<SpawnEntry, SpawnInstance> spawns;
    public PerChunkHolder<List<SpawnInstance>> SpawnsPerChunk => spawnsPerChunk;
    public FlatTreeList<SpawnEntry, SpawnInstance> Spawns => spawns;

    public SpawnsContainer(ICachedDatabaseProvider databaseProvider, IEnumerable<IVehicleAccessoryProvider> vehicleAccessories)
    {
        this.vehicleAccessories = vehicleAccessories.FirstOrDefault();
        this.databaseProvider = databaseProvider;
        spawns = new FlatTreeList<SpawnEntry, SpawnInstance>(entries);
    }
    
    public void LoadMap(int mapId)
    {
        if (mapId == LoadedMap)
            return;
        
        if (IsLoading)
            throw new Exception("Another load in progress");

        LoadModelsTasks(mapId).ListenErrors();
    }
    
    public void Clear()
    {
        for (int chunkX = 0; chunkX < Constants.Blocks; chunkX++)
        {
            for (int chunkZ = 0; chunkZ < Constants.Blocks; chunkZ++)
            {
                var list = spawnsPerChunk[(chunkX, chunkZ)];
                if (list != null)
                {
                    foreach (var spawn in list)
                    {
                        spawn.Dispose();
                    }
                }
            }
        }
        entries.Clear();
        spawnsPerChunk.Clear();
        LoadedMap = null;
    }

    public void AddExternalSpawn(SpawnInstance instance, ICreatureTemplate? creatureTemplate, IGameObjectTemplate? gameObjectTemplate)
    {
        var type = instance is CreatureSpawnInstance ? SpawnType.Creature : SpawnType.GameObject;
        var entry = entries.FirstOrDefault(e => e.Type == type && e.Entry == instance.Entry);
        if (entry == null)
        {
            entry = creatureTemplate != null ? new SpawnEntry(creatureTemplate) : new SpawnEntry(gameObjectTemplate!);
            entries.Add(entry);
        }
        entry.Spawns.Add(instance);
        spawnsPerChunk[instance.Chunk]!.Add(instance);
    }

    public void RemoveExternalSpawn(SpawnInstance instance)
    {
        var type = instance is CreatureSpawnInstance ? SpawnType.Creature : SpawnType.GameObject;
        var entry = entries.FirstOrDefault(e => e.Type == type && e.Entry == instance.Entry);
        entry?.Spawns.Remove(instance);
        spawnsPerChunk[instance.Chunk]?.Remove(instance);
    }

    private async Task LoadModelsTasks(int mapId)
    {
        IsLoading = true;
        try
        {
            Clear();
            
            // The queries and everything which is made of their rows run on the thread pool. Awaited straight from
            // here, the rows of a query were read in pieces on the game loop (an await inside the provider comes back
            // to the thread which started it) and the spawns of a whole map were made there in one go: both stopped
            // the frame for a hundred milliseconds and more.
            var (builtEntries, builtInstances) = await Task.Run(async () =>
            {
                var builtEntries = new List<SpawnEntry>();
                var builtInstances = new List<SpawnInstance>();
                var creatureSpawns = await databaseProvider.GetCreaturesByMapAsync(mapId);
                var gameObjectSpawns = await databaseProvider.GetGameObjectsByMapAsync(mapId);

                var creatureEvents = (await databaseProvider.GetGameEventCreaturesAsync()).GroupBy(x => x.Guid).ToDictionary(x => x.Key, x => x.ToList());
                var gameObjectEvents = (await databaseProvider.GetGameEventGameObjectsAsync()).GroupBy(x => x.Guid).ToDictionary(x => x.Key, x => x.ToList());

                var creatureTemplateAddons = (await databaseProvider.GetCreatureTemplateAddons()).ToDictionary(x => x.Entry);
                var creatureAddons = (await databaseProvider.GetCreatureAddons()).ToDictionary(x => x.Guid);

                var trinityEquipmentsList = await databaseProvider.GetCreatureEquipmentTemplates();
                var mangosEquipmentsList = await databaseProvider.GetMangosCreatureEquipmentTemplates();
                Dictionary<(uint, byte), IBaseEquipmentTemplate>? trinityEquipments =
                    trinityEquipmentsList?.ToDictionary(x => (x.Entry, x.Id), x => (IBaseEquipmentTemplate)x);
                Dictionary<uint, IBaseEquipmentTemplate>? mangosEquipments =
                    mangosEquipmentsList?.ToDictionary(x => x.Entry, x => (IBaseEquipmentTemplate)x);

                IBaseEquipmentTemplate? FindEquipment(ICreatureTemplate template, int equipmentId)
                {
                    var id = equipmentId == 0 ? (int?)template.EquipmentTemplateId ?? 0 : equipmentId;
                    if (id == 0)
                        return null;
                    if (trinityEquipments != null && trinityEquipments.TryGetValue((template.Entry, id == -1 ? (byte)1 : (byte)id), out var eq))
                        return eq;
                    return mangosEquipments != null && mangosEquipments.TryGetValue((uint)id, out eq) ? eq : null;
                }

                // (a rider has no row in creature, it is as its template says: there -1 is any of the sets)
                var riders = vehicleAccessories == null ? null : new VehicleRiderFinder(await vehicleAccessories.GetAll(), databaseProvider.GetCachedCreatureTemplate,
                    template => (creatureTemplateAddons.GetValueOrDefault(template.Entry), FindEquipment(template, template.EquipmentTemplateId.HasValue ? 0 : -1)));

                foreach (var creatureEntry in creatureSpawns.GroupBy(c => c.Entry))
                {
                    var template = await databaseProvider.GetCreatureTemplate(creatureEntry.Key);
                
                    if (template == null)
                        continue;
                
                    var entry = new SpawnEntry(template);

                    creatureTemplateAddons.TryGetValue(entry.Entry, out var creatureTemplateAddon);
                
                    foreach (var creatureData in creatureEntry)
                    {
                        var instance = new CreatureSpawnInstance(creatureData, template);

                        if (creatureEvents.TryGetValue(creatureData.Guid, out var events))
                            instance.GameEvents = events;
                    
                        creatureAddons.TryGetValue(creatureData.Guid, out var creatureAddon);
                        instance.Addon = (IBaseCreatureAddon?)creatureAddon ?? creatureTemplateAddon;

                        instance.Equipment = FindEquipment(template, (int)creatureData.EquipmentId);
                        instance.Riders = riders?.Find(creatureData.Entry, creatureData.Guid);

                        entry.Spawns.Add(instance);
                        builtInstances.Add(instance);
                    }
                    builtEntries.Add(entry);
                }

                foreach (var gameObjectEntry in gameObjectSpawns.GroupBy(c => c.Entry))
                {
                    var template = await databaseProvider.GetGameObjectTemplate(gameObjectEntry.Key);
                
                    if (template == null)
                        continue;
                
                    var entry = new SpawnEntry(template);
                    foreach (var gameobjectData in gameObjectEntry)
                    {
                        var instance = new GameObjectSpawnInstance(gameobjectData, template);
                        if (gameObjectEvents.TryGetValue(gameobjectData.Guid, out var events))
                            instance.GameEvents = events;
                    
                        entry.Spawns.Add(instance);
                    
                        builtInstances.Add(instance);
                    }
                    builtEntries.Add(entry);
                }

                return (builtEntries, builtInstances);
            });

            // in one go, on the game loop: nobody sees a half of a map
            foreach (var instance in builtInstances)
                spawnsPerChunk[instance.Chunk]!.Add(instance);
            foreach (var entry in builtEntries)
                entries.Add(entry);

            LoadedMap = mapId;
        }
        finally
        {
            IsLoading = false;
        }
    }
}