using System;
using System.Collections.Generic;
using System.Linq;

namespace WDE.PacketViewer.Extraction.Drafts;

/// <summary>A creature casts a spell once at each of some steps of its health, e.g. at 75, 50 and 25%.</summary>
internal static class HealthSteps
{
    /// <summary>In percent of the health: the hit which starts the cast takes a bit more or less.</summary>
    private const float SameStepPct = 5;
    /// <summary>Near its death one hit takes it far below the step.</summary>
    private const float NearDeathPct = 15;
    /// <summary>Two steps are at least that far from each other.</summary>
    private const float NextStepPct = 10;
    /// <summary>With more health it was hardly hurt: a timer.</summary>
    private const float HurtPct = 95;
    private const int FewestSteps = 2, FewestFights = 2;

    /// <returns>the steps from the highest one, null = the health does not start it</returns>
    public static IReadOnlyList<int>? Find(CombatObservation seen) => seen.HealthOfFirst.Count < FewestFights ? null : Find(seen.Health, seen.HealthOfFirst.Count);

    /// <summary>One fight can't tell a timer from the health, but these casts look more like the health: their pauses differ a lot, and there was less health at each.</summary>
    public static bool IsPossible(CombatObservation seen) => seen.HealthOfFirst.Count == 1 && seen.Health.TrueForAll(pct => pct <= HurtPct) &&
        (seen is { Repeat.Count: 0, Health: [<= CombatPlanner.LowHealthPct] } ||
         seen.Health.Count >= CastsOfSteps && seen.Repeat.Count > 1 && seen.Repeat.Max() >= UnevenPauses * seen.Repeat.Min() && IsLessEachTime(seen.Health));

    /// <summary>Of a single fight.</summary>
    private const int CastsOfSteps = 3, UnevenPauses = 2;

    /// <param name="health">at the casts, in their order</param>
    private static bool IsLessEachTime(IReadOnlyList<float> health)
    {
        for (int i = 1; i < health.Count; ++i)
            if (health[i - 1] > NearDeathPct && health[i - 1] - health[i] < NextStepPct)
                return false;
        return true;
    }

    /// <summary>What the creature says at one of the steps: it can have other words for each of them.</summary>
    /// <param name="line">with all the texts which come with the spell</param>
    /// <param name="step">one of the steps</param>
    /// <param name="steps">all of them</param>
    /// <param name="healthOf">the health of the creature each time it said a text</param>
    /// <returns>the line with the texts of the step, null = it says nothing then</returns>
    internal static SceneStep? LineAt(SceneStep line, int step, IReadOnlyList<int> steps, ILookup<string, float> healthOf)
    {
        // (without the health of a text it can be of each)
        List<SpokenLine> said = [.. line.Lines.Where(l => !healthOf.Contains(l.Text) || healthOf[l.Text].Any(health => steps.MinBy(s => MathF.Abs(s - health)) == step))];
        return said.Count == 0 ? null : SceneStep.Saying(line.Entry, said);
    }

    /// <param name="health">of the creature at each cast</param>
    /// <param name="fights">in which it cast the spell</param>
    internal static IReadOnlyList<int>? Find(IEnumerable<float> health, int fights)
    {
        var steps = new List<List<float>>();
        foreach (var pct in health.OrderDescending())
            if (steps.Count > 0 && (steps[^1][0] - pct <= SameStepPct || steps[^1][0] <= NearDeathPct))
                steps[^1].Add(pct);
            else if (pct > HurtPct || steps.Count > 0 && steps[^1][^1] - pct < NextStepPct)
                return null;
            else
                steps.Add([pct]);
        // (the lowest ones can be missing: the creature died, or the player left)
        return steps.Count >= FewestSteps && steps.TrueForAll(s => s.Count >= FewestFights && s.Count <= fights) ? [.. steps.Select(s => CombatPlanner.HealthLimitFor(s[0]))] : null;
    }
}
