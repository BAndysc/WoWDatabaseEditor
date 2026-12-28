using System;
using System.Threading.Tasks;
using WDE.Common.CoreVersion;
using WDE.Common.Database;

namespace WDE.QueryGenerators.Base;

/// <summary>The ids which a creature can give to its paths.</summary>
/// <param name="First">the usual one</param>
/// <param name="Count">1 = the paths of the creature are found by its own id, so nothing else can have the id</param>
public readonly record struct PathIdRange(uint First, uint Count);

public static class CreaturePathIds
{
    /// <summary>The id for a new path of one spawn. The databases mix several conventions, so the usual id
    /// can be a path of another creature already.</summary>
    public static Task<uint> FindPathId(this ICreaturePathAttachmentProvider attachment, IDatabaseProvider database, uint creatureGuid) =>
        FindFree(database, attachment.PathTable, attachment.PathIdsOf(creatureGuid));

    /// <summary>The id for a new path of all spawns of the entry.</summary>
    public static Task<uint> FindEntryPathId(this ICreaturePathAttachmentProvider attachment, IDatabaseProvider database, uint entry) =>
        FindFree(database, attachment.EntryPathTable, attachment.EntryPathIdsOf(entry));

    private static async Task<uint> FindFree(IDatabaseProvider database, WaypointTables table, PathIdRange ids)
    {
        if (ids.Count == 1)
            return ids.First;
        if (table != WaypointTables.WaypointData)
            throw new ArgumentOutOfRangeException(nameof(table), table, "Only these paths have ids of their own");
        for (uint id = ids.First; id < ids.First + ids.Count; ++id)
            if (await database.GetWaypointData(id) is not { Count: > 0 })
                return id;
        throw new InvalidOperationException($"All ids of paths from {ids.First} to {ids.First + ids.Count - 1} are used");
    }
}
