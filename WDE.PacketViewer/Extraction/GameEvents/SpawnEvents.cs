using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using WDE.Common.Database;

namespace WDE.PacketViewer.Extraction.GameEvents;

/// <summary>The game events with their spawns: without its event a decoration of a holiday would stand there all year.</summary>
public sealed class SpawnEvents
{
    private readonly ILookup<uint, short> ofCreature;
    private readonly ILookup<uint, short> ofGameObject;
    private readonly IReadOnlyDictionary<ushort, string?> names;

    /// <summary>An event with a minus is the one during which the spawn is away.</summary>
    public SpawnEvents(IEnumerable<IGameEventCreature> creatures, IEnumerable<IGameEventGameObject> gameObjects, IEnumerable<IGameEvent> events)
    {
        ofCreature = creatures.ToLookup(c => c.Guid, c => c.Event);
        ofGameObject = gameObjects.ToLookup(g => g.Guid, g => g.Event);
        names = events.DistinctBy(e => e.Entry).ToDictionary(e => e.Entry, e => e.Description);
    }

    public static async Task<SpawnEvents> Load(IDatabaseProvider database) =>
        new(await database.GetGameEventCreaturesAsync() ?? [], await database.GetGameEventGameObjectsAsync() ?? [], await database.GetGameEventsAsync() ?? []);

    /// <summary>The events which more than a half of the spawns have, a spawn can be there in several.</summary>
    public IReadOnlyList<short> UsualOf(bool isGameObject, IEnumerable<uint> spawns)
    {
        var events = isGameObject ? ofGameObject : ofCreature;
        var counts = new Dictionary<short, int>();
        int all = 0;
        foreach (var spawn in spawns)
        {
            ++all;
            foreach (var id in events[spawn])
                counts[id] = counts.GetValueOrDefault(id) + 1;
        }
        return counts.Where(c => c.Value * 2 > all).Select(c => c.Key).Order().ToList();
    }

    public string Describe(IReadOnlyList<short> events)
    {
        return $"Like most other spawns of the entry it is {string.Join(" and ", events.GroupBy(e => e > 0).Select(same =>
            $"{(same.Key ? "only there" : "away")} during {string.Join(", ", same.Select(Name))}"))}";

        string Name(short id)
        {
            var entry = (ushort)Math.Abs((int)id);
            return names.GetValueOrDefault(entry) is { Length: > 0 } name ? $"{name} ({entry})" : $"the event {entry}";
        }
    }
}
