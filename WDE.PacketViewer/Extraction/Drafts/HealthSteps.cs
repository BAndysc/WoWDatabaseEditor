using System.Collections.Generic;
using System.Linq;

namespace WDE.PacketViewer.Extraction.Drafts;

/// <summary>A creature casts a spell once at each of some steps of its health, e.g. at 75, 50 and 25%.</summary>
internal static class HealthSteps
{
    /// <summary>In percent of the health: the hit which starts the cast takes a bit more or less.</summary>
    private const float SameStepPct = 5;
    /// <summary>Two steps are at least that far from each other.</summary>
    private const float NextStepPct = 10;
    /// <summary>With more health it was hardly hurt: a timer.</summary>
    private const float HurtPct = 95;
    private const int FewestSteps = 2, FewestFights = 2;

    /// <returns>the steps from the highest one, null = the health does not start it</returns>
    public static IReadOnlyList<int>? Find(CombatObservation seen) => seen.HealthOfFirst.Count < FewestFights ? null : Find(seen.Health, seen.HealthOfFirst.Count);

    /// <param name="health">of the creature at each cast</param>
    /// <param name="fights">in which it cast the spell</param>
    internal static IReadOnlyList<int>? Find(IEnumerable<float> health, int fights)
    {
        var steps = new List<List<float>>();
        foreach (var pct in health.OrderDescending())
            if (steps.Count > 0 && steps[^1][0] - pct <= SameStepPct)
                steps[^1].Add(pct);
            else if (pct > HurtPct || steps.Count > 0 && steps[^1][^1] - pct < NextStepPct)
                return null;
            else
                steps.Add([pct]);
        // (the lowest ones can be missing: the creature died, or the player left)
        return steps.Count >= FewestSteps && steps.TrueForAll(s => s.Count >= FewestFights && s.Count <= fights) ? [.. steps.Select(s => CombatPlanner.HealthLimitFor(s[0]))] : null;
    }
}
