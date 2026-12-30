using System.Collections.Generic;
using System.Linq;
using WDE.PacketViewer.Mcp.SniffEvents;

namespace WDE.PacketViewer.Extraction;

/// <summary>Creatures which stand, give the player a credit for a quest, and go away then, e.g. scared by an item: that way is a part of the quest and no patrol.</summary>
internal static class SentAway
{
    /// <summary>In milliseconds: they stood there for so long before, and leave so soon after the credit.</summary>
    private const int StoodMs = 3000, LeavesMs = 10_000;
    /// <summary>The credit and what gives it are in the same update of the server.</summary>
    private const int SameUpdateMs = 250;
    /// <summary>It vanishes so soon after its way.</summary>
    private const int VanishesMs = 3000;

    /// <param name="sniffs">of the creatures</param>
    /// <param name="creatures">the seen ones</param>
    /// <returns>the entries of which at least one was sent away</returns>
    public static HashSet<uint> FindEntries(IReadOnlyList<SniffEventCollector> sniffs, IEnumerable<SniffedObject> creatures)
    {
        var credits = sniffs.Select(s => s.Events.Where(e => e.Type == SniffEventType.QuestKillCredit).Select(e => e.TimeMs).ToList()).ToList();
        var entries = new HashSet<uint>();
        if (credits.TrueForAll(c => c.Count == 0))
            return entries;
        foreach (var creature in creatures)
            if (!entries.Contains(creature.Entry) && creature.Sightings.Exists(s => credits[s.Sniff].Count > 0 && IsSent(sniffs[s.Sniff].EventsByGuid[creature.GuidString], credits[s.Sniff])))
                entries.Add(creature.Entry);
        return entries;
    }

    /// <param name="events">of the creature, in order</param>
    /// <param name="credits">when the player got one, for any creature</param>
    public static bool IsSent(IEnumerable<SniffEvent> events, IReadOnlyList<long> credits)
    {
        long? standsSince = null, creditAt = null, leftUntil = null;
        foreach (var e in events)
            switch (e.Type)
            {
                case SniffEventType.InRange or SniffEventType.Spawn:
                    (standsSince, creditAt, leftUntil) = (e.TimeMs, null, null);
                    break;
                // (a turn has no length)
                case SniffEventType.Move when e.DurationMs > 0:
                    if (creditAt is { } credit && e.TimeMs - credit <= LeavesMs)
                        return true;
                    // somebody else gave the credit, e.g. its guard who died: it leaves, and vanishes there
                    if (leftUntil != null || standsSince is { } stood && e.TimeMs - stood >= StoodMs && credits.Any(at => e.TimeMs - at is >= 0 and <= LeavesMs))
                        leftUntil = e.TimeMs + e.DurationMs;
                    (standsSince, creditAt) = (null, null);
                    break;
                case SniffEventType.Despawn when leftUntil is { } end && e.TimeMs - end is >= -SameUpdateMs and <= VanishesMs:
                    return true;
                case SniffEventType.CombatEnter or SniffEventType.Death:
                    (standsSince, creditAt, leftUntil) = (null, null, null);
                    break;
                case SniffEventType.SpellCast when creditAt == null && standsSince is { } since && e.TimeMs - since >= StoodMs && credits.Any(at => at - e.TimeMs is >= -SameUpdateMs and <= SameUpdateMs):
                    creditAt = e.TimeMs;
                    break;
            }
        return false;
    }
}
