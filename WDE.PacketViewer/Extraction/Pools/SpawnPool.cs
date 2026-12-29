using WDE.Common.Utils;
using System.Collections.Generic;
using System.Linq;

namespace WDE.PacketViewer.Extraction.Pools;

/// <summary>What the core has for spawns of which only some are there at a time.</summary>
public enum SpawnPoolKind
{
    /// <summary>`pool_template`</summary>
    Pool,
    /// <summary>`spawn_group` of CMaNGOS with a maximum</summary>
    SpawnGroup
}

/// <summary>A spawn of the database.</summary>
public readonly record struct PlacedSpawn(uint Guid, int Map, Vector3 Position)
{
    /// <summary>Null = the core has masks, or nobody asked for them.</summary>
    public SmallReadOnlyList<int>? Phases { get; init; }
}

/// <summary>Spawns of which the core lets only so many as the limit be there at a time (0 = all).</summary>
public sealed record SpawnPool(SpawnPoolKind Kind, uint Id, uint Limit, string Name)
{
    /// <summary>The spawns of one place (e.g. the kinds of ore which can be there) don't differ by more.</summary>
    public const float SamePlaceYards = 1;

    private readonly List<PlacedSpawn> spawns = [];
    private readonly List<SpawnPool> children = [];

    /// <summary>Its own, without those of the pools in it.</summary>
    public IReadOnlyList<PlacedSpawn> Spawns => spawns;
    public SpawnPool? Mother { get; private set; }

    /// <summary>It chooses what is at one place, not at which of the places.</summary>
    public bool IsOnePlace => children.Count == 0 && spawns.Count > 0 &&
                              spawns.All(s => s.Map == spawns[0].Map && Vector3.Distance(s.Position, spawns[0].Position) <= SamePlaceYards);

    public void Add(PlacedSpawn spawn) => spawns.Add(spawn);

    public void Add(SpawnPool child)
    {
        child.Mother = this;
        children.Add(child);
    }

    /// <summary>Of how many it chooses: a pool in it counts as one.</summary>
    public int Choices => spawns.Count + children.Count;

    /// <summary>With those of the pools in it.</summary>
    public IEnumerable<PlacedSpawn> AllSpawns() => spawns.Concat(children.SelectMany(c => c.AllSpawns()));
}
