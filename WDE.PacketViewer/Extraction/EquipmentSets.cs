using System.Collections.Generic;
using System.Threading.Tasks;
using WDE.QueryGenerators.Base;

namespace WDE.PacketViewer.Extraction;

/// <summary>The sets of the entries in the database, asked only once for all the creatures of an entry. Used for one extraction.</summary>
internal sealed class EquipmentSets(ICreatureEquipmentProvider? provider)
{
    private readonly Dictionary<uint, IReadOnlyList<EquipmentSet>> ofEntries = new();

    /// <summary>Spawns name the set which they have.</summary>
    public bool AreNamed => provider is { Rules.HasManySets: true };

    public async ValueTask<IReadOnlyList<EquipmentSet>> Of(uint entry)
    {
        if (!ofEntries.TryGetValue(entry, out var sets))
            ofEntries[entry] = sets = provider == null ? [] : await provider.GetSets(entry);
        return sets;
    }
}
