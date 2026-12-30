using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using WDE.Common.Database;

namespace WDE.PacketViewer.Extraction;

/// <summary>The spawns of the database, by the entry.</summary>
public sealed class GameObjectSpawns
{
    /// <summary>From here on one read of the whole table is faster: the gameobject table of the Trinity cores has no
    /// index on the entry, every query for an entry reads all rows.</summary>
    private const int ReadAllFrom = 6;

    private readonly Dictionary<uint, IReadOnlyList<IGameObject>> spawns = new();

    public IReadOnlyList<IGameObject> Of(uint entry) => spawns.GetValueOrDefault(entry) ?? [];
    /// <summary>Of all wanted entries.</summary>
    public IEnumerable<IGameObject> All => spawns.Values.SelectMany(s => s);

    public static async Task<GameObjectSpawns> Load(IDatabaseProvider database, IReadOnlyCollection<uint> entries, CancellationToken token)
    {
        var result = new GameObjectSpawns();
        var choices = (await database.GetGameObjectSpawnChoicesAsync()).ToLookup(c => c.Entry);
        if (entries.Count < ReadAllFrom)
        {
            foreach (var entry in entries)
            {
                token.ThrowIfCancellationRequested();
                result.spawns[entry] = SpawnChoiceExtensions.WithChoices(entry, await database.GetGameObjectsByEntryAsync(entry), [.. choices[entry]]);
            }
            return result;
        }

        var wanted = entries.ToHashSet();
        var all = (await database.GetGameObjectsAsync()).Where(g => wanted.Contains(g.Entry)).ToLookup(g => g.Entry);
        foreach (var entry in wanted)
            result.spawns[entry] = SpawnChoiceExtensions.WithChoices(entry, [.. all[entry]], [.. choices[entry]]);
        return result;
    }
}
