using WDE.QueryGenerators.Models;

namespace WDE.MapSpawns.Models.Phases;

/// <summary>A made up player: the quests it has and what else is true about it. Tells which phases it gets.</summary>
public sealed class PhasePlayer
{
    private readonly Dictionary<uint, PlayerQuestState> quests = new();
    private readonly Dictionary<string, string?> trueChecks = new();

    public PlayerQuestState StateOf(uint quest) => quests.GetValueOrDefault(quest);

    public void SetQuest(uint quest, PlayerQuestState state) => quests[quest] = state;

    public bool IsTrue(PhaseCheck check) => trueChecks.ContainsKey(check.Key);

    public void SetTrue(PhaseCheck check, bool value)
    {
        if (!value)
        {
            trueChecks.Remove(check.Key);
            return;
        }
        if (check.OneOf != null)
        {
            foreach (var other in trueChecks.Where(c => c.Value == check.OneOf).Select(c => c.Key).ToArray())
                trueChecks.Remove(other);
        }
        trueChecks[check.Key] = check.OneOf;
    }

    public bool Meets(PhaseConditions conditions)
    {
        if (conditions.Groups.Count == 0)
            return true;
        foreach (var group in conditions.Groups)
        {
            bool all = true;
            foreach (var check in group)
                all &= Meets(check);
            if (all)
                return true;
        }
        return false;
    }

    public bool Meets(PhaseCheck check)
    {
        bool met = check.Shared != null
            ? Meets(check.Shared)
            : check.Quest != 0
                ? (check.QuestStates & (1 << (int)StateOf(check.Quest))) != 0
                : IsTrue(check);
        return met != check.Negated;
    }

    /// <summary>The rules which matter for somebody in the first of the areas, the others are its parents.</summary>
    public static List<PhaseRule> RulesFor(IReadOnlyList<uint> areas, ILookup<uint, PhaseRule> rules)
    {
        var result = new List<PhaseRule>();
        for (int i = 0; i < areas.Count; i++)
        {
            foreach (var rule in rules[areas[i]])
            {
                // an area with its own row of a phase does not use the row of its parents
                if (i == 0 || !rules[areas[0]].Any(r => r.Phase == rule.Phase))
                    result.Add(rule);
            }
        }
        return result;
    }

    /// <summary>All single checks of the conditions, also the shared ones.</summary>
    public static IEnumerable<PhaseCheck> ChecksOf(PhaseConditions conditions)
    {
        foreach (var group in conditions.Groups)
        {
            foreach (var check in group)
            {
                if (check.Shared == null)
                    yield return check;
                else
                {
                    foreach (var shared in ChecksOf(check.Shared))
                        yield return shared;
                }
            }
        }
    }
}
