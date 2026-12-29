using System.Collections.Generic;
using System.Threading.Tasks;
using WDE.Common.Database;
using WDE.Module.Attributes;
using WDE.SqlQueryGenerator;

namespace WDE.QueryGenerators.Base;

/// <summary>What a creature holds: main hand, off hand, ranged. 0 = nothing there.</summary>
public readonly record struct EquipmentItems(uint MainHand, uint OffHand, uint Ranged)
{
    public bool IsEmpty => MainHand == 0 && OffHand == 0 && Ranged == 0;
}

/// <summary>A set of the database.</summary>
public readonly record struct EquipmentSet(uint Id, EquipmentItems Items);

/// <summary>What creatures come with: always the same items, or a random one of the sets of their entry.</summary>
/// <param name="Items">null = random</param>
public readonly record struct HeldSet(EquipmentItems? Items)
{
    public static readonly HeldSet Random = new(null);
    public bool IsRandom => Items == null;
}

/// <param name="Guid">of the spawn</param>
/// <param name="Held">what it comes with</param>
/// <param name="IsOwn">it is said for this spawn alone, a change of the entry does not reach it</param>
/// <param name="IsLocked">its row says more than the equipment: it can not be changed here</param>
public readonly record struct SpawnEquipment(uint Guid, HeldSet Held, bool IsOwn = false, bool IsLocked = false);

/// <summary>What the core can do with equipment.</summary>
/// <param name="HasManySets">An entry has a list of sets, spawns have one of them by its number or a random one.
/// False: an entry has one set, single spawns can have any other.</param>
/// <param name="SpawnsNameTheirSet">A spawn holds nothing until its row names a set.</param>
public readonly record struct EquipmentRules(bool HasManySets, bool SpawnsNameTheirSet);

/// <summary>Sets which are not in the database yet are added.</summary>
public sealed record EquipmentChange(uint Entry, string? Comment)
{
    /// <summary>Added after those the creature has, also when nobody gets them. Only with <see cref="EquipmentRules.HasManySets"/>.</summary>
    public IReadOnlyList<EquipmentItems> NewSets { get; init; } = [];
    /// <summary>The first set of the creature is wrong and gets these items, null = it is right. Only with <see cref="EquipmentRules.HasManySets"/>.</summary>
    public EquipmentItems? CorrectFirst { get; init; }
    /// <summary>For all creatures of the entry, null = stays as it is.</summary>
    public HeldSet? ForEntry { get; init; }
    public IReadOnlyList<SpawnEquipment> Spawns { get; init; } = [];
}

/// <summary>What creatures hold in their hands. Registered only for the cores which have the tables.</summary>
[NonUniqueProvider]
public interface ICreatureEquipmentProvider
{
    EquipmentRules Rules { get; }
    /// <summary>The sets of the entry, the first is the usual one.</summary>
    Task<IReadOnlyList<EquipmentSet>> GetSets(uint entry);
    /// <summary>What the spawns come with now.</summary>
    Task<IReadOnlyList<SpawnEquipment>> GetOfSpawns(uint entry, IReadOnlyList<ICreature> spawns);
    Task<IQuery> Change(EquipmentChange change);
}
