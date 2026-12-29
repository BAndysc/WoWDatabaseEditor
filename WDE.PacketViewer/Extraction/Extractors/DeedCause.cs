using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using WDE.Common.Database;
using WDE.Common.Services;
using WDE.PacketViewer.Extraction.Combat;
using WDE.PacketViewer.Extraction.Drafts;
using WDE.PacketViewer.Mcp.SniffEvents;

namespace WDE.PacketViewer.Extraction.Extractors;

/// <summary>What the player did right before the creatures of an entry did something.</summary>
/// <param name="Trigger">what it was, the last time</param>
/// <param name="Times">so often it came before</param>
/// <param name="All">the times which were looked at</param>
internal readonly record struct DeedCause(SceneTrigger Trigger, int Times, int All)
{
    /// <summary>More tell nothing new.</summary>
    private const int MaxLooked = 10;
    /// <summary>What comes sooner after the last deed belongs to it.</summary>
    private const int SameDeedMs = 5000;
    /// <summary>What was seen only once has to come so soon after its cause: the player does something all the time.</summary>
    private const int AtOnceMs = 1000;
    private const int MostTimes = 75;

    public async Task<string> Describe(ICachedDatabaseProvider database, IDbcSpellService spells) =>
        $"It comes when {await Trigger.Describe(database, spells)} ({Times} of {All} times): maybe the script belongs there";

    /// <param name="sniffs">the events of each, in the order of time</param>
    /// <param name="entry">of the creatures</param>
    /// <param name="types">of the events which count</param>
    /// <returns>the one which comes before most of them, or the quests which explain them together. Empty = nothing does</returns>
    public static IReadOnlyList<DeedCause> Find(IEnumerable<IReadOnlyList<SniffEvent>> sniffs, uint entry, IReadOnlyCollection<SniffEventType> types)
    {
        var causes = new List<SceneTrigger?>();
        foreach (var events in sniffs)
        {
            long? last = null;
            foreach (var e in events)
            {
                if (e.Entry != entry || !e.IsOfCreature || e.Guid == null || !types.Contains(e.Type) || e.InCombat == true)
                    continue;
                if (last is not { } before || e.TimeMs - before > SameDeedMs)
                    causes.Add(CauseOf(events, e));
                last = e.TimeMs;
                if (causes.Count == MaxLooked)
                    break;
            }
        }
        if (causes.OfType<SceneTrigger>().GroupBy(c => c.Description).MaxBy(g => g.Count()) is { } usual && Amounts.IsAtLeast(usual.Count(), causes.Count, MostTimes)
            && (causes.Count > 1 || usual.First().DelayMs <= AtOnceMs))
            return [new DeedCause(usual.Last(), usual.Count(), causes.Count)];
        return OfQuests(causes);
    }

    /// <summary>Who has several quests does something else at each.</summary>
    private static IReadOnlyList<DeedCause> OfQuests(List<SceneTrigger?> causes)
    {
        var quests = causes.OfType<SceneTrigger>().Where(c => c is { Kind: SceneTriggerKind.QuestAccept or SceneTriggerKind.QuestReward, DelayMs: <= AtOnceMs }).ToList();
        return quests.Count > 0 && Amounts.IsAtLeast(quests.Count, causes.Count, MostTimes)
            ? [.. quests.GroupBy(c => c.Description, (_, same) => same.ToList()).Select(same => new DeedCause(same[^1], same.Count, causes.Count))]
            : [];
    }

    /// <returns>null = nothing, or it only appeared: that is told in another place</returns>
    private static SceneTrigger? CauseOf(IReadOnlyList<SniffEvent> events, SniffEvent deed)
    {
        var trigger = SceneTrigger.Find(events, deed.Guid!, new HashSet<string> { deed.Guid! }, deed.TimeMs);
        if (trigger is { Kind: SceneTriggerKind.Spawn })
            trigger = trigger.Before;
        if (trigger is null or { Kind: SceneTriggerKind.Death or SceneTriggerKind.LowHealth })
            return null;
        trigger = trigger with { DelayMs = deed.TimeMs - trigger.TimeMs };
        if (trigger is not { Kind: SceneTriggerKind.UseItem, HitsMainActor: true })
            return trigger;
        // the player only attacks it
        return StartsFight(events, trigger.TimeMs, deed) ? null : trigger with { Description = $"the player casts {trigger.Id} on it" };
    }

    private static bool StartsFight(IReadOnlyList<SniffEvent> events, long hitMs, SniffEvent deed)
    {
        for (int i = events.FirstAt(hitMs - AtOnceMs); i < events.Count && events[i].TimeMs <= deed.TimeMs + AtOnceMs; ++i)
            if (events[i].Type == SniffEventType.CombatEnter && events[i].Guid == deed.Guid)
                return true;
        return false;
    }
}
