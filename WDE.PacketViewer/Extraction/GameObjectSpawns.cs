using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using WDE.Common.Database;

namespace WDE.PacketViewer.Extraction;

public static class GameObjectSpawns
{
    /// <summary>From here on one read of the whole table is faster: the gameobject table of the Trinity cores has no
    /// index on the entry, every query for an entry reads all rows.</summary>
    private const int ReadAllFrom = 6;

    /// <summary>The spawns of each entry, an empty list for an entry without spawns.</summary>
    public static async Task<Dictionary<uint, IReadOnlyList<IGameObject>>> Load(IDatabaseProvider database, IReadOnlyCollection<uint> entries, CancellationToken token)
    {
        var result = new Dictionary<uint, IReadOnlyList<IGameObject>>(entries.Count);
        if (entries.Count < ReadAllFrom)
        {
            foreach (var entry in entries)
            {
                token.ThrowIfCancellationRequested();
                result[entry] = await database.GetGameObjectsByEntryAsync(entry);
            }
            return result;
        }

        var wanted = entries.ToHashSet();
        foreach (var group in (await database.GetGameObjectsAsync()).Where(g => wanted.Contains(g.Entry)).GroupBy(g => g.Entry))
            result[group.Key] = group.ToList();
        foreach (var entry in wanted)
            result.TryAdd(entry, Array.Empty<IGameObject>());
        return result;
    }
}
