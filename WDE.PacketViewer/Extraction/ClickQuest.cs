using System.Collections.Generic;
using System.Linq;
using WDE.Common.Database;
using WDE.PacketViewer.Mcp.SniffEvents;
using WDE.QueryGenerators.Base;
using static WDE.Common.Database.GameDefines;

namespace WDE.PacketViewer.Extraction;

/// <param name="Quest">which the player needs</param>
/// <param name="States">of it</param>
public readonly record struct NeededQuest(uint Quest, QuestStates States);

/// <summary>Finds the quest without which nobody can click a creature: the server gives the flag to each player on his own.</summary>
public static class ClickQuest
{
    /// <summary>The next update of the creature comes that soon.</summary>
    private const int SoonMs = 2000;

    /// <param name="sniffs">the events of each, in the order of time</param>
    /// <param name="entry">of the creature</param>
    /// <returns>null = none, or it is not sure</returns>
    public static NeededQuest? Find(IEnumerable<IReadOnlyList<SniffEvent>> sniffs, uint entry)
    {
        uint? found = null;
        var alsoWhenComplete = false;
        foreach (var events in sniffs)
        {
            SniffEvent? accepted = null;
            long? completedAt = null;
            HashSet<uint> taken = [];
            foreach (var e in events)
            {
                if (e is { Type: SniffEventType.QuestAccept, Quest: { } quest })
                {
                    accepted = e;
                    taken.Add(quest);
                }
                else if (found != null && e.Quest == found && e.Type is SniffEventType.QuestObjectivesComplete)
                    completedAt = e.TimeMs;
                else if (e is { Type: SniffEventType.QuestReward or SniffEventType.QuestFailed, Quest: { } over })
                    taken.Remove(over);
                else if (e.Entry != entry)
                    continue;
                else if (e.Type == SniffEventType.PlayerSpellClick && found is { } needed && !taken.Contains(needed))
                    return null;
                else if (e.Type == SniffEventType.PlayerSpellClick || e.Type == SniffEventType.NpcFlagsChanged && IsLocked(e))
                    alsoWhenComplete |= e.TimeMs - completedAt > SoonMs;
                else if (e.Type == SniffEventType.NpcFlagsChanged && IsUnlocked(e))
                {
                    // (after a ride or a script it can be clicked again)
                    if (found is { } still && taken.Contains(still))
                        continue;
                    // something else unlocks it, too: a script, or its spawn
                    if (accepted == null || e.TimeMs - accepted.TimeMs > SoonMs || found is { } other && other != accepted.Quest)
                        return null;
                    found = (uint?)accepted.Quest;
                }
            }
        }
        return found is { } quests ? new NeededQuest(quests, alsoWhenComplete ? QuestStates.Taken : QuestStates.Incomplete) : null;
    }

    /// <summary>The same creature can be clicked on several quests, with another spell on each.</summary>
    /// <param name="sniffs">the events of each, in the order of time</param>
    /// <param name="clicks">of one creature, in all sniffs</param>
    /// <returns>empty = it casts one spell, or the quests don't tell which</returns>
    public static IReadOnlyList<ClickedSpell> FindSpells(IEnumerable<IReadOnlyList<SniffEvent>> sniffs, IReadOnlyList<SpellClicks.Click> clicks)
    {
        if (clicks.Select(c => c.Spell).OfType<uint>().Distinct().Count() < 2)
            return [];
        var spellOf = clicks.Where(c => c.Spell != null).DistinctBy(c => (c.Packet, c.Guid)).ToDictionary(c => (c.Packet, c.Guid));
        var quests = new Dictionary<(uint Spell, NpcSpellClickFlags Flags), List<uint>>();
        foreach (var events in sniffs)
        {
            // the last one which was taken is the one the player works on
            var log = new List<uint>();
            foreach (var e in events)
                if (e is { Type: SniffEventType.QuestAccept, Quest: { } taken })
                    log.Add(taken);
                else if (e is { Type: SniffEventType.QuestReward or SniffEventType.QuestFailed, Quest: { } over })
                    log.Remove(over);
                else if (e.Type == SniffEventType.PlayerSpellClick && e.Guid != null && spellOf.TryGetValue((e.Packet, e.Guid), out var click))
                {
                    if (log.Count == 0)
                        return [];
                    var key = (click.Spell!.Value, click.Flags);
                    if (!quests.TryGetValue(key, out var ofSpell))
                        quests[key] = ofSpell = [];
                    if (!ofSpell.Contains(log[^1]))
                        ofSpell.Add(log[^1]);
                }
        }
        // one of them can be the spell of something else
        return quests.Values.SelectMany(q => q).GroupBy(q => q).Any(q => q.Count() > 1) ? [] : [.. quests.Select(q => new ClickedSpell(q.Key.Spell, q.Key.Flags, q.Value))];
    }

    private static bool IsLocked(SniffEvent change) => ((NpcFlags)(change.OldValue ?? 0) & ~(NpcFlags)(change.Id ?? 0) & NpcFlags.SpellClick) != 0;

    private static bool IsUnlocked(SniffEvent change) => ((NpcFlags)(change.Id ?? 0) & ~(NpcFlags)(change.OldValue ?? 0) & NpcFlags.SpellClick) != 0;
}
