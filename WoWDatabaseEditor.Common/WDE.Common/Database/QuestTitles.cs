using System.Collections.Generic;
using System.Threading.Tasks;

namespace WDE.Common.Database;

/// <summary>Expansions replaced many quests by new ones with the same title.</summary>
public static class QuestTitles
{
    /// <param name="database">with the quests</param>
    /// <param name="title">to look for</param>
    /// <param name="quests">the ones to choose from</param>
    /// <returns>the only one with that title, null = none or several</returns>
    public static async Task<uint?> OnlyOneWithTitle(this IDatabaseProvider database, string title, IEnumerable<uint> quests)
    {
        uint? found = null;
        foreach (var quest in quests)
            if ((await database.GetQuestTemplate(quest))?.Name == title)
            {
                if (found != null)
                    return null;
                found = quest;
            }
        return found;
    }
}
