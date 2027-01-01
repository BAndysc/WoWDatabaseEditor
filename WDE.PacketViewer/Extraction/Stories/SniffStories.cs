using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using WDE.Common.Database;
using WDE.Common.Parameters;
using WDE.Common.Services;
using WDE.Module.Attributes;
using WDE.PacketViewer.Extraction.Drafts;
using WDE.PacketViewer.Mcp.SniffEvents;
using WDE.PacketViewer.ViewModels;

namespace WDE.PacketViewer.Extraction.Stories;

/// <summary>Sorts the suggestions of sniffs into stories, with the names of the database.</summary>
[AutoRegister]
[SingleInstance]
public class SniffStories(ICachedDatabaseProvider database, IDbcSpellService spells, IEnumerable<ISniffScriptUsageProvider> scriptUsage, IEnumerable<ILinesOfOthersProvider> linesOfOthers, IParameterFactory parameters)
{
    private readonly ScriptedLines scriptedLines = new(database, scriptUsage.FirstOrDefault(), linesOfOthers.FirstOrDefault());

    public async Task<List<SniffStory>> Build(IReadOnlyList<SniffEventCollector> sniffs, IReadOnlyList<SniffCandidate> candidates, CancellationToken token)
    {
        var quests = new Dictionary<uint, string>();
        foreach (var quest in sniffs.SelectMany(s => s.Events).Select(e => e.Quest).Concat(candidates.Select(c => c.Quest)).OfType<uint>().Distinct())
            if ((await database.GetQuestTemplate(quest))?.Name is { Length: > 0 } name || NameIn(sniffs, s => s.QuestNames, quest, out name))
                quests[quest] = $"{name} ({quest})";
        var objects = new Dictionary<uint, string>();
        foreach (var entry in sniffs.SelectMany(s => s.Objects.Values).Where(o => !o.IsCreature).Select(o => o.Entry).Concat(candidates.Where(c => c.IsGameObject).Select(c => c.Entry ?? 0)).Where(e => e != 0).Distinct())
            if ((await database.GetGameObjectTemplate(entry))?.Name is { Length: > 0 } name || NameIn(sniffs, s => s.GameObjectNames, entry, out name))
                objects[entry] = $"{name} ({entry})";
        var lines = sniffs.SelectMany(s => s.Events).Where(e => e is { Type: SniffEventType.Chat, IsOfCreature: true, Entry: not null, Text: not null }).Select(e => new LineOfCreature(e.Entry!.Value, e.Text!)).ToHashSet();
        var scripted = await scriptedLines.Find(lines);
        return await Task.Run(() => StoryBuilder.Build(sniffs, candidates, new Database(database, spells, sniffs, quests, objects, scripted, parameters.Factory("ItemParameter"))), token);
    }

    // what is new to the database has a name in the sniff
    private static bool NameIn(IReadOnlyList<SniffEventCollector> sniffs, Func<SniffEventCollector, Dictionary<uint, string>> names, uint id, [NotNullWhen(true)] out string? name)
    {
        foreach (var sniff in sniffs)
            if (names(sniff).TryGetValue(id, out name))
                return true;
        name = null;
        return false;
    }

    private sealed class Database(ICachedDatabaseProvider database, IDbcSpellService spells, IReadOnlyList<SniffEventCollector> sniffs,
        IReadOnlyDictionary<uint, string> quests, IReadOnlyDictionary<uint, string> objects, IReadOnlySet<LineOfCreature> scripted, IParameter<long> items) : IStoryDatabase
    {
        public string Quest(uint quest) => quests.GetValueOrDefault(quest) ?? $"Quest {quest}";

        public string Object(uint entry, bool isGameObject) => isGameObject
            ? objects.GetValueOrDefault(entry) ?? $"Gameobject {entry}"
            : database.GetCachedCreatureTemplate(entry)?.Name is { Length: > 0 } name || NameIn(sniffs, s => s.CreatureNames, entry, out name) ? $"{name} ({entry})" : $"Creature {entry}";

        public string Spell(uint spell) => spells.Named(spell);
        public string Item(uint item) => items.Items is { } names && names.TryGetValue(item, out var name) ? $"{name.Name} ({item})" : $"item {item}";
        public string Kind(string kind) => SniffSuggestionCategory.NameOf(kind);
        public bool IsScripted(LineOfCreature line) => scripted.Contains(line);
    }
}
