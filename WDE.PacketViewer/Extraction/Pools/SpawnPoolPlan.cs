using System;
using System.Collections.Generic;
using System.Linq;

namespace WDE.PacketViewer.Extraction.Pools;

public enum SpawnPoolStep
{
    /// <summary>The spawn becomes a member of the pool.</summary>
    Join,
    /// <summary>The spawn gets a pool of its own place, which is put into the pool: a pool fills itself with the pools in
    /// it first, a spawn next to them would never be there.</summary>
    JoinWithOwnPlace,
    /// <summary>Another spawn stands on the spot and has no pool: both get a new one, which chooses what is there.</summary>
    ShareSpot,
    /// <summary>The spawns nearby are in the pool, but so many of it were there at the same time that this one is not.</summary>
    IsFull
}

/// <summary>The pool a new spawn belongs to. The distance is the one to the nearest spawn of the entry in the pool, 0 = it is
/// at a place of the pool.</summary>
public readonly record struct SpawnPoolPlan(SpawnPoolStep Step, SpawnPool Pool, float Distance)
{
    /// <summary>So many of the nearest spawns of the entry are looked at.</summary>
    private const int Neighbours = 5;
    /// <summary>Further away is another zone.</summary>
    private const float MaxYards = 1000;

    /// <param name="pools">of the database</param>
    /// <param name="siblings">the other spawns of the entry</param>
    /// <param name="map">of the new spawn</param>
    /// <param name="position">of the new spawn</param>
    /// <param name="wasThere">if the spawn of the database was seen at the same time as the new one</param>
    /// <returns>null = it is always there</returns>
    public static SpawnPoolPlan? Find(SpawnPools pools, IEnumerable<PlacedSpawn> siblings, int map, Vector3 position, Func<uint, bool> wasThere)
    {
        if (pools.At(map, position) is { } here)
            return new SpawnPoolPlan(SpawnPoolStep.Join, here, 0);

        var nearest = siblings.Where(s => s.Map == map).Select(s => (Pool: pools.Of(s.Guid), Distance: Vector3.Distance(s.Position, position)))
            .Where(s => s.Distance <= MaxYards).OrderBy(s => s.Distance).Take(Neighbours).ToList();
        if (nearest.Count(s => s.Pool != null) * 2 <= nearest.Count)
            return null;

        var (near, distance) = nearest.First(s => s.Pool != null);
        if ((near!.IsOnePlace ? near.Mother : near) is not { } pool)
            return null;
        if (pool.Limit > 0 && pool.AllSpawns().Count(s => wasThere(s.Guid)) >= pool.Limit)
            return new SpawnPoolPlan(SpawnPoolStep.IsFull, pool, distance);
        return new SpawnPoolPlan(near.IsOnePlace ? SpawnPoolStep.JoinWithOwnPlace : SpawnPoolStep.Join, pool, distance);
    }

    /// <param name="others">the spawns which are there in the database</param>
    /// <param name="name">of the new pool</param>
    public static SpawnPoolPlan ForSpotOf(IEnumerable<PlacedSpawn> others, string name)
    {
        var place = new SpawnPool(SpawnPoolKind.Pool, 0, 1, name);
        foreach (var other in others)
            place.Add(other);
        return new SpawnPoolPlan(SpawnPoolStep.ShareSpot, place, 0);
    }

    /// <summary>It chooses what is on the very spot of the new spawn.</summary>
    public bool IsOfSpot => Distance == 0;

    public string Note
    {
        get
        {
            var name = $"{(Pool.Kind == SpawnPoolKind.Pool ? "pool" : "spawn group")} {Pool.Id} '{Pool.Name}'";
            var limit = Pool.Limit > 0 ? $" ({Pool.Limit} of {Pool.Choices} are there at once)" : "";
            return Step switch
            {
                SpawnPoolStep.IsFull => $"The spawns of the entry nearby are in the {name}, but {Pool.Limit} or more of them were there together with this one: " +
                                        "either it is always there, or the limit is too low",
                SpawnPoolStep.ShareSpot => $"A new pool chooses if it is there, or the {(Pool.Spawns.Count == 1 ? "spawn" : "spawns")} {string.Join(", ", Pool.Spawns.Select(s => s.Guid))} on the same spot",
                _ when IsOfSpot => $"Something else can be on the same spot: it becomes a member of its {name}",
                _ => $"It is put into the {name}{limit} like the spawn of the entry {Distance:0} yd away"
            };
        }
    }
}
