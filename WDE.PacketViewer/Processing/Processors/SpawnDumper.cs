using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using WDE.Common.Database;
using WDE.Common.Exceptions;
using WDE.Common.Services;
using WDE.Common.Services.IdGenerator;
using WDE.Module.Attributes;
using WDE.PacketViewer.Utils;
using WDE.QueryGenerators.Base;
using WDE.QueryGenerators.Models;
using WDE.SqlQueryGenerator;
using WowPacketParser.Proto;
using WowPacketParser.Proto.Processing;

namespace WDE.PacketViewer.Processing.Processors;

[AutoRegister]
public class SpawnDumper : PacketProcessor<bool>, IPacketTextDumper
{
    private readonly IIdGeneratorService idGenerator;
    private readonly ICachedDatabaseProvider cachedDatabaseProvider;
    private readonly IQueryGenerator<CreatureSpawnModelEssentials> creatureQueryProvider;
    private readonly IQueryGenerator<GameObjectSpawnModelEssentials> gameObjectQueryProvider;
    private Dictionary<UniversalGuid, SpawnData> spawnedCreatures = new();
    private Dictionary<UniversalGuid, SpawnData> spawnedGameObjects = new();

    /// <summary>Only the spawns the world database does not have: no spawn of the same entry on the same map within
    /// <see cref="MatchDistance"/> yards (plus the database spawn's wander distance) - and respawns of one spawn are
    /// written once. A review aid: wandering creatures seen far from their spawn point and random-entry spawns
    /// (retail picks one of several entries for one spawn point) are reported too.</summary>
    public bool OnlyMissing { get; set; }
    private const float MatchDistance = 5;

    public SpawnDumper(IIdGeneratorService idGenerator,
        ICachedDatabaseProvider cachedDatabaseProvider,
        IQueryGenerator<CreatureSpawnModelEssentials> creatureQueryProvider,
        IQueryGenerator<GameObjectSpawnModelEssentials> gameObjectQueryProvider)
    {
        this.idGenerator = idGenerator;
        this.cachedDatabaseProvider = cachedDatabaseProvider;
        this.creatureQueryProvider = creatureQueryProvider;
        this.gameObjectQueryProvider = gameObjectQueryProvider;
    }

    public async Task<string> Generate()
    {
        var q = Queries.BeginTransaction(DataDatabaseType.World);
        if (OnlyMissing)
            await KeepOnlyMissing();

        uint creatureStartGuid = 0, gameObjectStartGuid = 0;
        if (DumperDryRun.IsActive)
        {
            // a preview: placeholder guids, the user's guid range is not touched
            // far above any real spawn: the preview SQL, if ever executed, must not delete existing spawns (guid 1, 2...)
            creatureStartGuid = gameObjectStartGuid = 4000000000;
            q.Comment("preview - the guids (4000000000+) are placeholders; the real run allocates them from the guid range");
        }
        else
        try
        {
            if (spawnedCreatures.Count > 0)
                creatureStartGuid = (uint)await idGenerator.GetNextRange(new CreatureGuidIdType(), spawnedCreatures.Count);
            if (spawnedGameObjects.Count > 0)
                gameObjectStartGuid = (uint)await idGenerator.GetNextRange(new GameObjectGuidIdType(), spawnedGameObjects.Count);
        }
        catch (IdSourceNotConfiguredException)
        {
            throw new UserException("The guid source is not configured. Please set it in the settings.");
        }
        catch (NoMoreIdsException e)
        {
            throw new UserException(e.Message + " Please extend the range in the settings.");
        }

        if (spawnedCreatures.Count > 0)
        {
            var startGuid = creatureStartGuid;
            var spawns = spawnedCreatures.Values.Select((data, index) =>
                new CreatureSpawnModelEssentials()
                {
                    Entry = data.Entry,
                    Guid = (uint)(startGuid + index),
                    Map = (int)data.MapId,
                    SpawnMask = 1,
                    PhaseMask = 1,
                    X = data.Position.X,
                    Y = data.Position.Y,
                    Z = data.Position.Z,
                    O = data.Orientation,
                    Respawn = new RespawnTime((int)data.SpawnTimeSecs),
                    __comment = cachedDatabaseProvider.GetCachedCreatureTemplate(data.Entry)?.Name
                }).ToList();
            foreach (var spawn in spawns)
            {
                q.Add(creatureQueryProvider.Delete(spawn));
            }
            q.Add(creatureQueryProvider.BulkInsert(spawns));
        }

        if (spawnedGameObjects.Count > 0)
        {
            var startGuid = gameObjectStartGuid;
            var spawns = spawnedGameObjects.Values.Select((data, index) =>
                new GameObjectSpawnModelEssentials()
                {
                    Entry = data.Entry,
                    Guid = (uint)(startGuid + index),
                    Map = (int)data.MapId,
                    SpawnMask = 1,
                    PhaseMask = 1,
                    X = data.Position.X,
                    Y = data.Position.Y,
                    Z = data.Position.Z,
                    O = data.Orientation,
                    Respawn = new RespawnTime((int)data.SpawnTimeSecs),
                    Rotation0 = data.Rotation.X,
                    Rotation1 = data.Rotation.Y,
                    Rotation2 = data.Rotation.Z,
                    Rotation3 = data.Rotation.W,
                    State = data.GameObjectState,
                    AnimProgress = (byte)data.GameObjectAnimProgress,
                    __comment = cachedDatabaseProvider.GetCachedGameObjectTemplate(data.Entry)?.Name
                }).ToList();
            foreach (var spawn in spawns)
            {
                q.Add(gameObjectQueryProvider.Delete(spawn));
            }
            q.Add(gameObjectQueryProvider.BulkInsert(spawns));
        }

        return q.Close().QueryString;
    }

    private async Task KeepOnlyMissing()
    {
        var creatures = await cachedDatabaseProvider.GetCreaturesAsync();
        var gameObjects = await cachedDatabaseProvider.GetGameObjectsAsync();
        // a grid of 50 yd cells per map: only the cells around a sniffed spawn are compared
        const float cell = 50;
        static (int, int, int) Cell(int map, float x, float y) => (map, (int)MathF.Floor(x / cell), (int)MathF.Floor(y / cell));
        var creatureGrid = creatures.GroupBy(c => Cell(c.Map, c.X, c.Y)).ToDictionary(g => g.Key, g => g.ToList());
        var gameObjectGrid = gameObjects.GroupBy(g => Cell(g.Map, g.X, g.Y)).ToDictionary(g => g.Key, g => g.ToList());
        IEnumerable<T> Near<T>(Dictionary<(int, int, int), List<T>> grid, uint map, Vector3 position)
        {
            var (m, cx, cy) = Cell((int)map, position.X, position.Y);
            for (int dx = -1; dx <= 1; ++dx)
            for (int dy = -1; dy <= 1; ++dy)
                if (grid.TryGetValue((m, cx + dx, cy + dy), out var list))
                    foreach (var item in list)
                        yield return item;
        }

        bool CreatureInDatabase(SpawnData data) =>
            Near(creatureGrid, data.MapId, data.Position).Any(c => c.Entry == data.Entry &&
                Vector3.Distance(new Vector3(c.X, c.Y, c.Z), data.Position) <= MatchDistance + Math.Min(c.WanderDistance, cell - MatchDistance));

        bool GameObjectInDatabase(SpawnData data) =>
            Near(gameObjectGrid, data.MapId, data.Position).Any(g => g.Entry == data.Entry && Vector3.Distance(new Vector3(g.X, g.Y, g.Z), data.Position) <= MatchDistance);

        spawnedCreatures = Dedupe(spawnedCreatures.Where(pair => !CreatureInDatabase(pair.Value)));
        spawnedGameObjects = Dedupe(spawnedGameObjects.Where(pair => !GameObjectInDatabase(pair.Value)));
    }

    // a creature that respawned (or was seen again with a new guid) is one spawn
    private static Dictionary<UniversalGuid, SpawnData> Dedupe(IEnumerable<KeyValuePair<UniversalGuid, SpawnData>> spawns)
    {
        var result = new Dictionary<UniversalGuid, SpawnData>();
        foreach (var (guid, data) in spawns)
        {
            if (result.Values.Any(r => r.Entry == data.Entry && r.MapId == data.MapId && Vector3.Distance(r.Position, data.Position) <= MatchDistance))
                continue;
            result[guid] = data;
        }
        return result;
    }

    protected override unsafe bool Process(ref readonly PacketBase basePacket, ref readonly PacketUpdateObject packet)
    {
        foreach (ref readonly var create in packet.Created.AsSpan())
        {
            if (create.CreateType != CreateObjectType.InRange)
                continue;
            if (create.Guid.Type != UniversalHighGuid.Vehicle && create.Guid.Type != UniversalHighGuid.Creature && create.Guid.Type != UniversalHighGuid.GameObject)
                continue;

            Vector3 position = default;
            Vector4 rotation = default;
            float orientation = default;

            if (create.Movement != null)
            {
                position = create.Movement->Position.ToVector3();
                orientation = create.Movement->Orientation;
            }
            else if (create.Stationary != null)
            {
                position = create.Stationary->Position.ToVector3();
                orientation = create.Stationary->Orientation;
            }

            if (create.Rotation != null)
            {
                rotation = new Vector4(create.Rotation->X,
                                    create.Rotation->Y,
                                    create.Rotation->Z,
                                    create.Rotation->W);
            }

            uint gameObjectState = 0;
            uint gameObjectAnimProgress = 0;

            if (create.Guid.Type == UniversalHighGuid.GameObject)
            {
                if (create.Values.TryGetInt(UpdateFields.GameObjectBytes1, out var bytes1))
                {
                    gameObjectState = (uint)(bytes1 & 0xFF);
                    gameObjectAnimProgress = (uint)(bytes1 >> 24) & 0xFF;
                }
            }

            SpawnData data = new SpawnData(
                create.Guid.Entry,
                position,
                rotation,
                orientation,
                create.Guid.GetMapId(),
                300,
                gameObjectState,
                gameObjectAnimProgress);
            if (create.Guid.Type == UniversalHighGuid.GameObject)
                spawnedGameObjects[create.Guid] = data;
            else
                spawnedCreatures[create.Guid] = data;
        }
        return default;
    }

    public record SpawnData(
        uint Entry,
        Vector3 Position,
        Vector4 Rotation,
        float Orientation,
        uint MapId,
        uint SpawnTimeSecs,
        uint GameObjectState,
        uint GameObjectAnimProgress
        )
    {

    }
}