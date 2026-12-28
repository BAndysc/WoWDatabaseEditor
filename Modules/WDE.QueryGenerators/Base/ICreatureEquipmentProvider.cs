using System.Collections.Generic;
using System.Threading.Tasks;
using WDE.Module.Attributes;
using WDE.SqlQueryGenerator;

namespace WDE.QueryGenerators.Base;

/// <summary>What a creature holds: main hand, off hand, ranged. 0 = nothing there.</summary>
public readonly record struct EquipmentItems(uint MainHand, uint OffHand, uint Ranged)
{
    public bool IsEmpty => MainHand == 0 && OffHand == 0 && Ranged == 0;
}

/// <summary>What creatures hold in their hands. Registered only for the cores which have the tables.</summary>
[NonUniqueProvider]
public interface ICreatureEquipmentProvider
{
    /// <summary>False: a creature has one set only, the one of its template.</summary>
    bool HasManySets { get; }
    /// <summary>True: a spawn holds nothing until its row names a set. False: it has the first one, or that of its template.</summary>
    bool SpawnsNameTheirSet { get; }
    /// <summary>The sets of the creature with their ids.</summary>
    Task<IReadOnlyList<(uint Id, EquipmentItems Items)>> GetSets(uint entry);
    /// <summary>Adds the sets after those the creature has. Where it can have one only, it gets the first of them.
    /// With forSpawns all spawns of the creature get the first of the sets, on cores where they name it.</summary>
    Task<IQuery> Add(uint entry, IReadOnlyList<EquipmentItems> sets, bool forSpawns, string? comment);
}
