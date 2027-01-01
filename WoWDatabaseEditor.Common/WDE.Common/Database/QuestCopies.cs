using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace WDE.Common.Database;

/// <summary>Many quests exist once for each class or race: a player has only one of them, but what happens with it happens with all of them.</summary>
public static class QuestCopies
{
    /// <summary>The same quest for the players who can't have this one, from the same giver.</summary>
    /// <param name="database">with the quests</param>
    /// <param name="quest">to start with</param>
    /// <param name="isReward">who takes it back counts, and not who gives it</param>
    /// <param name="giver">null = everybody who has the quest</param>
    /// <returns>without the quest itself</returns>
    public static async Task<IReadOnlyList<uint>> CopiesOf(this IDatabaseProvider database, uint quest, bool isReward, uint? giver = null)
    {
        if (await database.GetQuestTemplate(quest) is not { Name.Length: > 0 } own || !IsRestricted(own))
            return [];
        var relations = (isReward ? await database.GetAllQuestEnders() : await database.GetAllQuestStarters()) ?? [];
        var givers = relations.Where(r => r.Quest == quest && (giver == null || r.Entry == giver)).Select(r => (r.Type, r.Entry)).ToHashSet();
        var copies = new SortedSet<uint>();
        foreach (var other in relations.Where(r => r.Quest != quest && givers.Contains((r.Type, r.Entry))).Select(r => r.Quest).Distinct())
            if (await database.GetQuestTemplate(other) is { } template && template.Name == own.Name && IsForOthers(own, template))
                copies.Add(other);
        return [.. copies];
    }

    /// <summary>Some have only the giver or only the one who takes it back in common.</summary>
    public static async Task<IReadOnlyList<uint>> CopiesOf(this IDatabaseProvider database, uint quest) =>
        [.. (await database.CopiesOf(quest, false)).Union(await database.CopiesOf(quest, true)).Order()];

    private static bool IsRestricted(IQuestTemplate quest) => quest.AllowableClasses != CharacterClasses.None || quest.AllowableRaces != CharacterRaces.None;

    /// <summary>No player can have both.</summary>
    private static bool IsForOthers(IQuestTemplate one, IQuestTemplate other) =>
        one.AllowableClasses != CharacterClasses.None && other.AllowableClasses != CharacterClasses.None && (one.AllowableClasses & other.AllowableClasses) == 0 ||
        one.AllowableRaces != CharacterRaces.None && other.AllowableRaces != CharacterRaces.None && (one.AllowableRaces & other.AllowableRaces) == 0;
}
