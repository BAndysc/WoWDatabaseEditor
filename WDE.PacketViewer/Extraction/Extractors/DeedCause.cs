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
    /// <summary>The times of the deed were looked at, and not the ones of what the creature did.</summary>
    public bool IsOfDeeds { get; init; }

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
        // (when the quest is complete there are no more: such a play lacks a step)
        var credited = new HashSet<SceneTrigger>();
        foreach (var events in sniffs)
        {
            long? last = null;
            foreach (var e in events)
            {
                if (e.Entry != entry || !e.IsOfCreature || e.Guid == null || !types.Contains(e.Type) || e.InCombat == true && e.Type != SniffEventType.EntryChanged || IsBackAgain(e))
                    continue;
                if (last is not { } before || e.TimeMs - before > SameDeedMs)
                {
                    var cause = CauseOf(events, e);
                    causes.Add(cause);
                    if (cause != null && GivesCredit(events, cause.TimeMs))
                        credited.Add(cause);
                }
                last = e.TimeMs;
                if (causes.Count == MaxLooked)
                    break;
            }
        }
        if (causes.OfType<SceneTrigger>().GroupBy(c => c.Description).MaxBy(g => g.Count()) is { } usual && Amounts.IsAtLeast(usual.Count(), causes.Count, MostTimes)
            && (causes.Count > 1 || usual.First().DelayMs <= AtOnceMs))
            return [new DeedCause(usual.LastOrDefault(credited.Contains) ?? usual.Last(), usual.Count(), causes.Count)];
        return OfQuests(causes);
    }

    /// <summary>It was another creature for a while, and that is over.</summary>
    internal static bool IsBackAgain(SniffEvent e) => e.Type == SniffEventType.EntryChanged && e.Id == e.Entry;

    private static bool GivesCredit(IReadOnlyList<SniffEvent> events, long timeMs)
    {
        for (int i = events.FirstAt(timeMs); i < events.Count && events[i].TimeMs <= timeMs + SceneBuilder.SameMomentMs; ++i)
            if (events[i].Type == SniffEventType.QuestKillCredit)
                return true;
        return false;
    }

    /// <summary>Who has several quests does something else at each.</summary>
    private static IReadOnlyList<DeedCause> OfQuests(List<SceneTrigger?> causes)
    {
        var quests = causes.OfType<SceneTrigger>().Where(c => c is { Kind: SceneTriggerKind.QuestAccept or SceneTriggerKind.QuestReward, DelayMs: <= AtOnceMs }).ToList();
        return quests.Count > 0 && Amounts.IsAtLeast(quests.Count, causes.Count, MostTimes)
            ? [.. quests.GroupBy(c => c.Description, (_, same) => same.ToList()).Select(same => new DeedCause(same[^1], same.Count, causes.Count))]
            : [];
    }

    /// <summary>The gossip options of the creatures after which they cast at once, whatever else they cast at other times.</summary>
    /// <param name="events">of the sniff, in the order of time</param>
    /// <param name="entry">of the creatures</param>
    /// <param name="withinMs">the cast comes that soon</param>
    /// <returns>counted are the times when the option was selected</returns>
    public static IEnumerable<DeedCause> OfOwnOptions(IReadOnlyList<SniffEvent> events, uint entry, int withinMs)
    {
        var selected = events.Where(e => e is { Type: SniffEventType.GossipSelect, IsOfCreature: true, Guid: not null } && e.Entry == entry).Select(e => SceneTrigger.Of(e)!).GroupBy(t => t.Deed);
        foreach (var option in selected)
            if (option.Where(t => IsAnsweredWithCast(events, t, withinMs)).ToList() is { Count: > 0 } answered)
                yield return new DeedCause(answered[^1], answered.Count, option.Count()) { IsOfDeeds = true };
    }

    private static bool IsAnsweredWithCast(IReadOnlyList<SniffEvent> events, SceneTrigger option, int withinMs)
    {
        for (int i = events.FirstAt(option.TimeMs); i < events.Count && events[i].TimeMs <= option.TimeMs + withinMs; ++i)
            if (events[i] is { Type: SniffEventType.SpellCast, Spell: > 0 } cast && cast.Guid == option.Guid)
                return true;
        return false;
    }

    /// <summary>So long after the hit the creature answers, and the player gets the credit.</summary>
    private const int CreditMs = 300;

    /// <summary>The spells of the player, or of what the player drives, which the creatures answer with a cast while the player gets a credit. Also in fights: e.g. a hit of a cannon ends them.</summary>
    /// <param name="events">of the sniff, in the order of time</param>
    /// <param name="entry">of the creatures</param>
    /// <param name="ownCredits">which the player gets for their death anyway</param>
    /// <returns>counted are the casts</returns>
    public static IEnumerable<DeedCause> OfCreditedHits(IReadOnlyList<SniffEvent> events, uint entry, IReadOnlySet<uint> ownCredits)
    {
        var hits = new Dictionary<uint, List<SceneTrigger>>();
        var casts = new Dictionary<uint, int>();
        foreach (var cast in events)
        {
            if (cast is not { Type: SniffEventType.SpellCast, IsOfCreature: true, Spell: { } spell, Guid: { } guid } || cast.Entry != entry)
                continue;
            casts[spell] = casts.GetValueOrDefault(spell) + 1;
            if (CreditedHitOn(events, guid, cast.TimeMs, ownCredits) is { } hit)
            {
                if (!hits.TryGetValue(spell, out var ofSpell))
                    hits[spell] = ofSpell = [];
                var trigger = SceneTrigger.OfHit(hit);
                ofSpell.Add(trigger with { DelayMs = cast.TimeMs - hit.TimeMs, Description = OnIt(trigger) });
            }
        }
        foreach (var (spell, found) in hits)
            if (found.GroupBy(t => t.Id).MaxBy(g => g.Count()) is { } usual && Amounts.IsAtLeast(usual.Count(), casts[spell], MostTimes))
                yield return new DeedCause(usual.Last(), usual.Count(), casts[spell]);
    }

    private static SniffEvent? CreditedHitOn(IReadOnlyList<SniffEvent> events, string guid, long castMs, IReadOnlySet<uint> ownCredits)
    {
        SniffEvent? hit = null;
        var hasCredit = false;
        for (int i = events.FirstAt(castMs - CreditMs); i < events.Count && events[i].TimeMs <= castMs + CreditMs; ++i)
            if (events[i] is { Type: SniffEventType.QuestKillCredit, Id: { } credit })
                hasCredit |= hit != null && !ownCredits.Contains(credit);
            else if (events[i].TimeMs <= castMs && events[i].Guid != guid && SceneTrigger.IsAimedByOwnPlayer(events[i]) && events[i].IsOn(guid))
                hit = events[i];
        return hasCredit ? hit : null;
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
        // the player only attacks it. (but that alone makes no other creature of it)
        return deed.Type != SniffEventType.EntryChanged && StartsFight(events, trigger.TimeMs, deed) ? null : trigger with { Description = OnIt(trigger) };
    }

    private static string OnIt(SceneTrigger hit) => $"{(hit.IsOfVehicle ? "what the player controls" : "the player")} casts {hit.Id} on it";

    private static bool StartsFight(IReadOnlyList<SniffEvent> events, long hitMs, SniffEvent deed)
    {
        for (int i = events.FirstAt(hitMs - AtOnceMs); i < events.Count && events[i].TimeMs <= deed.TimeMs + AtOnceMs; ++i)
            if (events[i].Type == SniffEventType.CombatEnter && events[i].Guid == deed.Guid)
                return true;
        return false;
    }
}
