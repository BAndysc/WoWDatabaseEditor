using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using WDE.Common.Database;
using WDE.PacketViewer.Extraction.Drafts.Models;

namespace WDE.PacketViewer.Extraction.Drafts;

/// <summary>An event of a creature which waits for a quest that it doesn't have: it never happens.</summary>
/// <param name="Type">the quest is accepted or rewarded</param>
/// <param name="Quest">which the script waits for</param>
/// <param name="Title">of that quest, null = it does not exist</param>
/// <param name="NewQuest">the only one of the creature with the same title, null = there is none</param>
public readonly record struct OldQuestEvent(SmartEventType Type, uint Quest, string? Title, uint? NewQuest)
{
    /// <summary>In words.</summary>
    public string Moment => $"{(Type == SmartEventType.AcceptedQuest ? "accepts" : "hands in")} the quest {Quest}{(Title == null ? "" : $" \"{Title}\"")}";
    /// <summary>What the creature lacks.</summary>
    public string Why => Type == SmartEventType.AcceptedQuest ? "it does not give that one" : "it does not take that one back";
}

/// <summary>Expansions replaced many quests by new ones with the same title, and the scripts of their creatures still wait for the old ones.</summary>
internal sealed class OldQuestEvents
{
    private readonly ICachedDatabaseProvider database;
    private readonly ILookup<uint, uint> given, takenBack;

    private OldQuestEvents(ICachedDatabaseProvider database, ILookup<uint, uint> given, ILookup<uint, uint> takenBack)
    {
        this.database = database;
        this.given = given;
        this.takenBack = takenBack;
    }

    /// <returns>null = the database can't tell which quests the creatures have</returns>
    public static async Task<OldQuestEvents?> Load(ICachedDatabaseProvider database) =>
        await database.GetAllQuestStarters() is { } starters && await database.GetAllQuestEnders() is { } enders ? new OldQuestEvents(database, OfCreatures(starters), OfCreatures(enders)) : null;

    private static ILookup<uint, uint> OfCreatures(IEnumerable<IQuestRelation> relations) => relations.Where(r => r.Type == QuestRelationObjectType.Creature).ToLookup(r => r.Entry, r => r.Quest);

    private readonly record struct Wait(SmartEventType Type, uint Quest);

    private async Task<HashSet<Wait>> WaitsOf(uint entry) => (await database.GetScriptForAsync(entry, (int)entry, SmartScriptType.Creature))
        .Select(line => new Wait((SmartEventType)line.EventType, (uint)line.EventParam1)).Where(w => w.Type is SmartEventType.AcceptedQuest or SmartEventType.RewardQuest).ToHashSet();

    /// <summary>The script does something when the player has done that with the quest.</summary>
    public async Task<bool> WaitsFor(uint entry, SmartEventType type, uint quest) => await WaitsOf(entry) is var waits && (waits.Contains(new Wait(type, quest)) || waits.Contains(new Wait(type, 0)));

    /// <param name="entry">of a creature, whose own script is meant</param>
    public async Task<IReadOnlyList<OldQuestEvent>> Of(uint entry)
    {
        if (!given.Contains(entry) && !takenBack.Contains(entry))
            return [];
        var waits = await WaitsOf(entry);
        var result = new List<OldQuestEvent>();
        foreach (var (type, quest) in waits)
        {
            var own = (type == SmartEventType.AcceptedQuest ? given : takenBack)[entry].ToHashSet();
            if (quest == 0 || own.Contains(quest))
                continue;
            var title = (await database.GetQuestTemplate(quest))?.Name;
            var same = new List<uint>();
            foreach (var other in title == null ? [] : own)
                if (!waits.Contains(new Wait(type, other)) && !waits.Contains(new Wait(type, 0)) && (await database.GetQuestTemplate(other))?.Name == title)
                    same.Add(other);
            result.Add(new OldQuestEvent(type, quest, title, same is [var only] ? only : null));
        }
        return result;
    }
}
