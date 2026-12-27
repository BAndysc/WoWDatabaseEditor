using System.Collections.Generic;
using System.Linq;
using WDE.Common.Database;
using WDE.QueryGenerators.Models;

namespace WDE.QueryGenerators.Generators;

/// <summary>Makes rules of the rows of phase_area and conditions.</summary>
internal static class TrinityPhaseRules
{
    private const int MaxDepth = 5;
    private const int Horde = 67;

    public static List<PhaseRule> Build(IEnumerable<(uint area, uint phase)> areas, IReadOnlyList<IConditionLine> conditions,
        IReadOnlyDictionary<int, IReadOnlyList<IConditionLine>> references)
    {
        var ofPhase = conditions.ToLookup(c => c.SourceGroup);
        var rules = new List<PhaseRule>();
        foreach (var (area, phase) in areas)
        {
            // (conditions with the area 0 are the ones of all areas of the phase)
            rules.Add(new PhaseRule
            {
                Area = area,
                Phase = phase,
                Conditions = Convert(ofPhase[phase].Where(c => c.SourceEntry == 0 || c.SourceEntry == area), references, 0)
            });
        }
        return rules;
    }

    private static PhaseConditions Convert(IEnumerable<IConditionLine> lines, IReadOnlyDictionary<int, IReadOnlyList<IConditionLine>> references, int depth)
    {
        var groups = new List<IReadOnlyList<PhaseCheck>>();
        foreach (var group in lines.GroupBy(l => l.ElseGroup).OrderBy(g => g.Key))
        {
            var checks = new List<PhaseCheck>();
            foreach (var line in group)
            {
                if (line.ConditionType >= 0)
                    checks.Add(Convert(line));
                // the server ignores a reference which does not exist
                else if (depth < MaxDepth && references.TryGetValue(line.ConditionType, out var shared) && shared.Count > 0)
                    checks.Add(new PhaseCheck { Negated = line.NegativeCondition != 0, Shared = Convert(shared, references, depth + 1) });
            }
            groups.Add(checks);
        }
        return groups.Count == 0 ? PhaseConditions.None : new PhaseConditions { Groups = groups };
    }

    private static PhaseCheck Convert(IConditionLine line)
    {
        bool negated = line.NegativeCondition != 0;
        int quest = line.ConditionType switch
        {
            8 => 1 << (int)PlayerQuestState.Rewarded,
            9 => 1 << (int)PlayerQuestState.InProgress,
            14 => 1 << (int)PlayerQuestState.NotTaken,
            28 => 1 << (int)PlayerQuestState.Complete,
            47 => TrinityQuestStatusMask.ToStates(line.ConditionValue2),
            _ => 0
        };
        if (quest != 0)
            return new PhaseCheck { Quest = (uint)line.ConditionValue1, QuestStates = quest, Negated = negated };

        var (text, parameter) = Describe(line);
        return new PhaseCheck
        {
            Negated = negated,
            Text = text,
            Parameter = parameter,
            Value = line.ConditionValue1,
            Key = $"{line.ConditionType}:{line.ConditionValue1}:{line.ConditionValue2}:{line.ConditionValue3}",
            OneOf = line.ConditionType == 6 ? "faction" : null
        };
    }

    private static (string text, string? parameter) Describe(IConditionLine line) => line.ConditionType switch
    {
        1 => ("Has the aura {0}", "SpellParameter"),
        2 => ("Has the item {0}", "ItemParameter"),
        3 => ("Wears the item {0}", "ItemParameter"),
        5 => ("Reputation with {0}", "FactionParameter"),
        6 => (line.ConditionValue1 == Horde ? "Is Horde" : "Is Alliance", null),
        7 => ($"Has {{0}} at {line.ConditionValue2} or more", "SkillParameter"),
        11 => ($"World state {{0}} is {line.ConditionValue2}", null),
        12 => ("The event {0} is active", "GameEventParameter"),
        15 => ("Class: {0}", "ClassMaskParameter"),
        16 => ("Race: {0}", "RaceMaskParameter"),
        17 => ("Has the achievement {0}", "AchievementParameter"),
        20 => (line.ConditionValue1 == 0 ? "Is male" : "Is female", null),
        25 => ("Knows the spell {0}", "SpellParameter"),
        27 => ($"Level {Comparison(line.ConditionValue2)} {{0}}", null),
        48 => ($"The quest objective {{0}} is at {line.ConditionValue3}", null),
        49 => ("Difficulty: {0}", "DifficultyParameter"),
        56 => ("Player condition {0}", null),
        _ => ($"Condition of type {line.ConditionType} ({line.ConditionValue1}, {line.ConditionValue2}, {line.ConditionValue3})", null)
    };

    private static string Comparison(long type) => type switch
    {
        0 => "=",
        1 => ">",
        2 => "<",
        3 => ">=",
        _ => "<="
    };
}
