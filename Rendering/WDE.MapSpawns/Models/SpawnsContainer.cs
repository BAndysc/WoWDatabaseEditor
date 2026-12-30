using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using WDE.Common.Database;
using WDE.Common.Services;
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
    /// <summary>For creatures which are made later than the ones of the map. Null: no map was loaded.</summary>
    CreatureLooks? Looks { get; }
    /// <summary>Which creature is shown on spawns with several. Null: no map was loaded.</summary>
    SpawnChoices? Choices { get; }
    void LoadMap(int mapId);
    PerChunkHolder<List<SpawnInstance>> SpawnsPerChunk { get; }
    FlatTreeList<SpawnEntry, SpawnInstance> Spawns { get; }
    void Clear();
    /// <summary>Changes with every spawn which comes or goes: for lists which are made of the spawns.</summary>
    int Revision { get; }
    /// <summary>Reads the map again and compares it with the spawns which are shown. Changes nothing itself.</summary>
    Task<List<SpawnDifference>> FindChanges(int mapId, IReadOnlyList<SpawnInstance> shown);

    /// <summary>In which state the server spawns the gameobject now.</summary>
    Task<int> GetState(IGameObject spawn, IGameObjectTemplate template);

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
    private readonly IGameObjectStateProvider? gameObjectStates;
    private readonly ISpellService spells;
    public bool IsLoading { get; private set; }
    public int? LoadedMap { get; private set; }
    public CreatureLooks? Looks { get; private set; }
    public SpawnChoices? Choices { get; private set; }
    private readonly ConcurrentDictionary<SpawnRef, uint> pickedEntries = new();
    public int Revision { get; private set; }

    private ObservableCollection<SpawnEntry> entries = new();
    private PerChunkHolder<List<SpawnInstance>> spawnsPerChunk = new();
    public FlatTreeList<SpawnEntry, SpawnInstance> spawns;
    public PerChunkHolder<List<SpawnInstance>> SpawnsPerChunk => spawnsPerChunk;
    public FlatTreeList<SpawnEntry, SpawnInstance> Spawns => spawns;

    public SpawnsContainer(ICachedDatabaseProvider databaseProvider, IEnumerable<IVehicleAccessoryProvider> vehicleAccessories,
        IEnumerable<IGameObjectStateProvider> gameObjectStates, ISpellService spells)
    {
        this.gameObjectStates = gameObjectStates.FirstOrDefault();
        this.spells = spells;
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
        Revision++;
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
        Revision++;
    }

    public void RemoveExternalSpawn(SpawnInstance instance)
    {
        var type = instance is CreatureSpawnInstance ? SpawnType.Creature : SpawnType.GameObject;
        var entry = entries.FirstOrDefault(e => e.Type == type && e.Entry == instance.Entry);
        entry?.Spawns.Remove(instance);
        spawnsPerChunk[instance.Chunk]?.Remove(instance);
        Revision++;
    }

    public async Task<int> GetState(IGameObject spawn, IGameObjectTemplate template) =>
        (await SpawnStates.Load(gameObjectStates, spawn.Guid)).Of(spawn, template);

    private async Task LoadModelsTasks(int mapId)
    {
        IsLoading = true;
        try
        {
            Clear();

            var (builtEntries, builtInstances, looks, choices) = await ReadMap(mapId);

            // in one go, on the game loop: nobody sees a half of a map
            foreach (var instance in builtInstances)
                spawnsPerChunk[instance.Chunk]!.Add(instance);
            foreach (var entry in builtEntries)
                entries.Add(entry);

            Looks = looks;
            Choices = choices;
            LoadedMap = mapId;
            Revision++;
        }
        finally
        {
            IsLoading = false;
        }
    }

    public async Task<List<SpawnDifference>> FindChanges(int mapId, IReadOnlyList<SpawnInstance> shown)
    {
        var (differences, looks, choices) = await Task.Run(async () =>
        {
            // all at once: just after a change the cache has none, and would ask for them one by one
            var creatureTemplates = (await databaseProvider.GetCreatureTemplatesAsync()).ToDictionary(x => x.Entry);
            var gameObjectTemplates = (await databaseProvider.GetGameObjectTemplatesAsync()).ToDictionary(x => x.Entry);
            var now = await ReadMap(mapId, creatureTemplates, gameObjectTemplates);
            return (SpawnDifferences.Find(shown, now.Instances), now.Looks, now.Choices);
        });
        if (LoadedMap == mapId)
        {
            Looks = looks;
            Choices = choices;
        }
        return differences;
    }

    private sealed record MapSpawns(List<SpawnEntry> Entries, List<SpawnInstance> Instances, CreatureLooks Looks, SpawnChoices Choices);

    // The queries and everything which is made of their rows run on the thread pool. Awaited straight from
    // the game loop, the rows of a query were read in pieces there (an await inside the provider comes back
    // to the thread which started it) and the spawns of a whole map were made there in one go: both stopped
    // the frame for a hundred milliseconds and more.
    private Task<MapSpawns> ReadMap(int mapId, Dictionary<uint, ICreatureTemplate>? creatureTemplates = null,
        Dictionary<uint, IGameObjectTemplate>? gameObjectTemplates = null) => Task.Run(async () =>
    {
        var builtEntries = new List<SpawnEntry>();
        var builtInstances = new List<SpawnInstance>();
        var creatureSpawns = await databaseProvider.GetCreaturesByMapAsync(mapId);
        var gameObjectSpawns = await databaseProvider.GetGameObjectsByMapAsync(mapId);

        var creatureEvents = (await databaseProvider.GetGameEventCreaturesAsync()).GroupBy(x => x.Guid).ToDictionary(x => x.Key, x => x.ToList());
        var gameObjectEvents = (await databaseProvider.GetGameEventGameObjectsAsync()).GroupBy(x => x.Guid).ToDictionary(x => x.Key, x => x.ToList());

        var creatureAddons = (await databaseProvider.GetCreatureAddons()).ToDictionary(x => x.Guid);

        var looks = new CreatureLooks(await databaseProvider.GetCreatureTemplateAddons(),
            await databaseProvider.GetCreatureEquipmentTemplates(),
            await databaseProvider.GetMangosCreatureEquipmentTemplates(),
            vehicleAccessories == null ? null : await vehicleAccessories.GetAll(),
            creatureTemplates == null ? databaseProvider.GetCachedCreatureTemplate : creatureTemplates.GetValueOrDefault, spells);

        var choices = await SpawnChoices.Load(databaseProvider,
            entry => creatureTemplates == null ? databaseProvider.GetCachedCreatureTemplate(entry)?.Name : creatureTemplates.GetValueOrDefault(entry)?.Name,
            entry => gameObjectTemplates == null ? databaseProvider.GetCachedGameObjectTemplate(entry)?.Name : gameObjectTemplates.GetValueOrDefault(entry)?.Name,
            pickedEntries);

        foreach (var creatureEntry in creatureSpawns.Select(choices.Shown).GroupBy(c => c.Entry))
        {
            var template = creatureTemplates == null ? await databaseProvider.GetCreatureTemplate(creatureEntry.Key) : creatureTemplates.GetValueOrDefault(creatureEntry.Key);

            if (template == null)
                continue;

            var entry = new SpawnEntry(template);

            foreach (var creatureData in creatureEntry)
            {
                var instance = new CreatureSpawnInstance(creatureData, template) { Candidates = choices.CandidatesOf(creatureData) };

                if (creatureEvents.TryGetValue(creatureData.Guid, out var events))
                    instance.GameEvents = events;

                creatureAddons.TryGetValue(creatureData.Guid, out var creatureAddon);
                looks.Dress(instance, creatureData, template, creatureAddon);

                entry.Spawns.Add(instance);
                builtInstances.Add(instance);
            }
            builtEntries.Add(entry);
        }

        var states = await SpawnStates.Load(gameObjectStates);
        foreach (var gameObjectEntry in gameObjectSpawns.Select(choices.Shown).GroupBy(c => c.Entry))
        {
            var template = gameObjectTemplates == null ? await databaseProvider.GetGameObjectTemplate(gameObjectEntry.Key) : gameObjectTemplates.GetValueOrDefault(gameObjectEntry.Key);

            if (template == null)
                continue;

            var entry = new SpawnEntry(template);
            foreach (var gameobjectData in gameObjectEntry)
            {
                var instance = new GameObjectSpawnInstance(gameobjectData, template)
                {
                    Candidates = choices.CandidatesOf(gameobjectData),
                    State = states.Of(gameobjectData, template)
                };
                if (gameObjectEvents.TryGetValue(gameobjectData.Guid, out var events))
                    instance.GameEvents = events;

                entry.Spawns.Add(instance);

                builtInstances.Add(instance);
            }
            builtEntries.Add(entry);
        }

        return new MapSpawns(builtEntries, builtInstances, looks, choices);
    });
}
