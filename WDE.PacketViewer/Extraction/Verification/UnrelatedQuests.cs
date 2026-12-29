using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using WDE.Common.Database;
using WDE.PacketViewer.Extraction.Drafts.Models;

namespace WDE.PacketViewer.Extraction.Verification;

/// <summary>Finds the events of quests which their creature has nothing to do with: often left from an older version of the game, where another quest was there.</summary>
public static class UnrelatedQuests
{
    /// <param name="events">of the script</param>
    /// <param name="entry">of the creature</param>
    /// <param name="database">has the quests of the creature</param>
    /// <returns>a note for each quest which the creature does not give or end</returns>
    public static async Task<IReadOnlyList<string>> NotesOf(IReadOnlyList<SmartEvent> events, uint entry, IDatabaseProvider database)
    {
        var notes = new List<string>();
        foreach (var same in events.Index().Where(e => e.Item is { Id: SmartEventType.AcceptedQuest or SmartEventType.RewardQuest } && e.Item.Params[0] > 0)
                     .GroupBy(e => (e.Item.Id, Quest: (uint)e.Item.Params[0])))
        {
            var (id, quest) = same.Key;
            var isAccepted = id == SmartEventType.AcceptedQuest;
            var related = await (isAccepted ? database.GetQuestStarters(quest) : database.GetQuestEnders(quest));
            if (!related.Any(r => r.Type == QuestRelationObjectType.Creature && r.Entry == entry))
                notes.Add($"Event {string.Join(", ", same.Select(e => e.Index))}: the creature {(isAccepted ? "does not give" : "is not the end of")} the {await database.NamedQuest(quest)} in this database, " +
                          "so the event never runs, unless a game event brings the quest. The script can be from an older version of the game, where another quest was there");
        }
        return notes;
    }
}
