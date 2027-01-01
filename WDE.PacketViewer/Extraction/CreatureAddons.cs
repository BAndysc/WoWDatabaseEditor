using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using WDE.Common.Database;

namespace WDE.PacketViewer.Extraction;

/// <summary>The addon rows of the database, as they are during one comparison: they are needed for each creature by several extractors, and a query for each
/// takes longer than all the rest when the database is on another computer.</summary>
/// <param name="database">with the rows</param>
/// <param name="ofMany">all rows are read at once, otherwise only the ones which are asked for</param>
public sealed class CreatureAddons(IDatabaseProvider database, bool ofMany)
{
    private Dictionary<uint, ICreatureAddon?>? ofSpawns;
    private Dictionary<uint, ICreatureTemplateAddon?>? ofEntries;

    /// <returns>null = the spawn has no row of its own, the one of the entry counts</returns>
    public async ValueTask<ICreatureAddon?> OfSpawn(ICreature spawn)
    {
        ofSpawns ??= ofMany ? (await database.GetCreatureAddons()).ToDictionary(a => a.Guid, ICreatureAddon? (a) => a) : [];
        if (!ofSpawns.TryGetValue(spawn.Guid, out var row) && !ofMany)
            ofSpawns[spawn.Guid] = row = await database.GetCreatureAddon(spawn.Entry, spawn.Guid);
        return row;
    }

    public async ValueTask<ICreatureTemplateAddon?> OfEntry(uint entry)
    {
        ofEntries ??= ofMany ? (await database.GetCreatureTemplateAddons()).ToDictionary(a => a.Entry, ICreatureTemplateAddon? (a) => a) : [];
        if (!ofEntries.TryGetValue(entry, out var row) && !ofMany)
            ofEntries[entry] = row = await database.GetCreatureTemplateAddon(entry);
        return row;
    }

    /// <summary>The row which counts for the spawn.</summary>
    public async ValueTask<IBaseCreatureAddon?> Of(ICreature spawn) => (IBaseCreatureAddon?)await OfSpawn(spawn) ?? await OfEntry(spawn.Entry);
}
