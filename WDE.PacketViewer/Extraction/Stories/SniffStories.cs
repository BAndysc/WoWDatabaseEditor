using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using WDE.Common.Database;
using WDE.Common.Services;
using WDE.Module.Attributes;
using WDE.PacketViewer.Mcp.SniffEvents;
using WDE.PacketViewer.ViewModels;

namespace WDE.PacketViewer.Extraction.Stories;

/// <summary>Sorts the suggestions of sniffs into stories, with the names of the database.</summary>
[AutoRegister]
[SingleInstance]
public class SniffStories(ICachedDatabaseProvider database, IDbcSpellService spells)
{
    public async Task<List<SniffStory>> Build(IReadOnlyList<SniffEventCollector> sniffs, IReadOnlyList<SniffCandidate> candidates, CancellationToken token)
    {
        var quests = new Dictionary<uint, string>();
        foreach (var quest in sniffs.SelectMany(s => s.Events).Select(e => e.Quest).Concat(candidates.Select(c => c.Quest)).OfType<uint>().Distinct())
            quests[quest] = await database.GetQuestTemplate(quest) is { Name: { Length: > 0 } name } ? $"{name} ({quest})" : $"Quest {quest}";
        var objects = new Dictionary<uint, string>();
        foreach (var entry in sniffs.SelectMany(s => s.Objects.Values).Where(o => !o.IsCreature).Select(o => o.Entry).Concat(candidates.Where(c => c.IsGameObject).Select(c => c.Entry ?? 0)).Where(e => e != 0).Distinct())
            if (await database.GetGameObjectTemplate(entry) is { Name: { Length: > 0 } name })
                objects[entry] = $"{name} ({entry})";
        return await Task.Run(() => StoryBuilder.Build(sniffs, candidates, new Names(database, spells, quests, objects)), token);
    }

    private sealed class Names(ICachedDatabaseProvider database, IDbcSpellService spells, IReadOnlyDictionary<uint, string> quests, IReadOnlyDictionary<uint, string> objects) : IStoryNames
    {
        public string Quest(uint quest) => quests.GetValueOrDefault(quest) ?? $"Quest {quest}";

        public string Object(uint entry, bool isGameObject) => isGameObject
            ? objects.GetValueOrDefault(entry) ?? $"Gameobject {entry}"
            : database.GetCachedCreatureTemplate(entry)?.Name is { Length: > 0 } name ? $"{name} ({entry})" : $"Creature {entry}";

        public string Spell(uint spell) => spells.Named(spell);
        public string Kind(string kind) => SniffSuggestionCategory.NameOf(kind);
    }
}
