using System.Collections.Generic;
using System.Linq;
using WDE.PacketViewer.Extraction.Extractors;
using WDE.PacketViewer.Mcp.SniffEvents;
using UnitFlags = WDE.Common.Database.GameDefines.UnitFlags;

namespace WDE.PacketViewer.Extraction.Combat;

/// <summary>What changes in the creatures of an entry right when their fights begin: before that nobody can fight them, or they are friendly.</summary>
public sealed class FightEnablers
{
    /// <summary>A scene can wait a bit from the change to the attack.</summary>
    private const int BeforeFightMs = 5000;
    /// <summary>In percent of the fights. The faction which an aura lends to a few of them is something else.</summary>
    private const int MostFights = 50;

    private readonly List<SniffEvent> flags = [], factions = [];
    private int fights;

    /// <summary>The changes of one creature which wait for its next fight.</summary>
    internal sealed class Pending
    {
        public SniffEvent? Flags, Faction;
        public long? FightAt;
    }

    internal void Add(Pending unit, SniffEvent e)
    {
        switch (e.Type)
        {
            case SniffEventType.CombatEnter:
                fights++;
                unit.FightAt = e.TimeMs;
                Take(ref unit.Flags, flags, e.TimeMs);
                Take(ref unit.Faction, factions, e.TimeMs);
                break;
            case SniffEventType.UnitFlagsChanged when IsFreed(e):
                AddChange(ref unit.Flags, flags, unit, e);
                break;
            case SniffEventType.UnitFlagsChanged:
                unit.Flags = null;
                break;
            case SniffEventType.FactionChanged:
                AddChange(ref unit.Faction, factions, unit, e);
                break;
        }
    }

    /// <summary>Some of the flags are gone, and no new one came.</summary>
    private static bool IsFreed(SniffEvent e) => ((UnitFlags)(long)(e.OldValue ?? 0), (UnitFlags)(e.Id ?? 0)) is var (old, now) && old.HasFlag(now) && old != now;

    /// <summary>The packet in which a fight begins has the changes after it.</summary>
    private static void AddChange(ref SniffEvent? pending, List<SniffEvent> seen, Pending unit, SniffEvent e)
    {
        if (unit.FightAt is { } start && e.TimeMs - start <= FightRecorder.SameUpdateMs)
            seen.Add(e);
        else
            pending = e;
    }

    private static void Take(ref SniffEvent? pending, List<SniffEvent> seen, long fightAt)
    {
        if (pending != null && fightAt - pending.TimeMs <= BeforeFightMs)
            seen.Add(pending);
        pending = null;
    }

    /// <param name="ofSpawn">the faction which it takes at its spawn, that has a note of its own</param>
    /// <returns>null = nothing changes, or only in a few fights</returns>
    public string? Describe(uint? ofSpawn)
    {
        var freed = MostFrequent(flags);
        var hostile = MostFrequent(factions);
        if (hostile is [{ Id: { } faction }, ..] && faction == ofSpawn)
            hostile = null;
        if ((freed ?? hostile) is not [var first, ..] times)
            return null;
        List<string> changes = [];
        if (freed != null)
            changes.Add($"loses the unit flags {(UnitFlags)((long)freed[0].OldValue! & ~(long)(freed[0].Id ?? 0))}");
        if (hostile != null)
            changes.Add($"takes the faction {hostile[0].Id} instead of {hostile[0].OldValue}");
        return $"It {string.Join(" and ", changes)} right when its fight begins ({times.Count} of {fights} fights, packet {first.Packet}), which the draft does not add, unless the script which is there does it already. " +
               "Something makes it fight, e.g. a step of a scene or an option of its gossip: see sniff_events before that packet, sniff_scene_draft drafts the change. " +
               "When the database gives it the values from before, nobody can fight it without that";
    }

    private List<SniffEvent>? MostFrequent(List<SniffEvent> changes) =>
        changes.GroupBy(e => (e.OldValue, e.Id)).MaxBy(g => g.Count())?.ToList() is { } same && Amounts.IsAtLeast(same.Count, fights, MostFights) ? same : null;
}
