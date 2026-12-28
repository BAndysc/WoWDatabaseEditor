using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using WDE.Common.Database;

namespace WDE.PacketViewer.Extraction.Pools;

/// <summary>The pools of the creatures or of the gameobjects of the database.</summary>
public sealed class SpawnPools
{
    private readonly Dictionary<uint, SpawnPool> ofSpawn = new();
    private readonly Dictionary<int, List<SpawnPool>> placesOfMap = new();

    /// <param name="pools">with their spawns and mothers</param>
    public SpawnPools(IEnumerable<SpawnPool> pools)
    {
        foreach (var pool in pools)
        {
            foreach (var spawn in pool.Spawns)
                ofSpawn[spawn.Guid] = pool;
            if (pool is not { Kind: SpawnPoolKind.Pool, IsOnePlace: true })
                continue;
            if (!placesOfMap.TryGetValue(pool.Spawns[0].Map, out var places))
                places = placesOfMap[pool.Spawns[0].Map] = [];
            places.Add(pool);
        }
    }

    public SpawnPool? Of(uint spawn) => ofSpawn.GetValueOrDefault(spawn);

    /// <summary>The pool which chooses what is at the place.</summary>
    public SpawnPool? At(int map, Vector3 position) => placesOfMap.GetValueOrDefault(map)?
        .FirstOrDefault(p => Vector3.Distance(p.Spawns[0].Position, position) <= SpawnPool.SamePlaceYards);

    public static async Task<SpawnPools> Load(IDatabaseProvider database, bool gameObjects)
    {
        var pools = (await database.GetPoolTemplatesAsync() ?? []).ToDictionary(t => t.Entry,
            t => new SpawnPool(SpawnPoolKind.Pool, t.Entry, t.MaxLimit, t.Description));
        foreach (var nesting in await database.GetPoolNestingsAsync() ?? [])
            if (pools.TryGetValue(nesting.PoolId, out var child) && pools.TryGetValue(nesting.MotherPool, out var mother) && child.Mother == null && !IsIn(mother, child))
                mother.Add(child);

        IReadOnlyList<IPoolSpawnMember> members = gameObjects ? await database.GetPoolGameObjectsAsync() ?? [] : await database.GetPoolCreaturesAsync() ?? [];
        var ofGuid = new Dictionary<uint, SpawnPool>();
        foreach (var member in members)
            if (pools.TryGetValue(member.PoolEntry, out var pool))
                ofGuid[member.Guid] = pool;

        var type = gameObjects ? SpawnGroupTemplateType.GameObject : SpawnGroupTemplateType.Creature;
        var groups = (await database.GetSpawnGroupTemplatesAsync()).OfType<ISpawnGroupTemplateAdvanced>().Where(g => g.Type == type && g.MaxCount > 0)
            .ToDictionary(g => g.Id, g => new SpawnPool(SpawnPoolKind.SpawnGroup, g.Id, (uint)g.MaxCount, g.Name));
        if (groups.Count > 0)
            foreach (var member in await database.GetSpawnGroupSpawnsAsync())
                if (groups.TryGetValue(member.TemplateId, out var group))
                    ofGuid.TryAdd(member.Guid, group);

        foreach (var spawn in await FindPlaces(database, gameObjects, ofGuid.Keys))
            ofGuid[spawn.Guid].Add(spawn);
        return new SpawnPools(pools.Values.Concat(groups.Values));
    }

    private static bool IsIn(SpawnPool pool, SpawnPool other)
    {
        for (var mother = pool; mother != null; mother = mother.Mother)
            if (mother == other)
                return true;
        return false;
    }

    private static async Task<IEnumerable<PlacedSpawn>> FindPlaces(IDatabaseProvider database, bool gameObjects, IReadOnlyCollection<uint> guids)
    {
        if (guids.Count == 0)
            return [];
        // only the guid is looked at
        var keys = guids.Select(g => new SpawnKey(0, g));
        return gameObjects
            ? (await database.GetGameObjectsAsync(keys)).Select(g => new PlacedSpawn(g.Guid, g.Map, new Vector3(g.X, g.Y, g.Z)))
            : (await database.GetCreaturesAsync(keys)).Select(c => new PlacedSpawn(c.Guid, c.Map, new Vector3(c.X, c.Y, c.Z)));
    }
}
