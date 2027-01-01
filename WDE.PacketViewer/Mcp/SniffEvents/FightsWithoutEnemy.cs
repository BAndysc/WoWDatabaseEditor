using System;
using System.Collections.Generic;
using System.Linq;
using WDE.Common.Utils;
using WDE.PacketViewer.Extraction;
using WDE.PacketViewer.Extraction.Combat;

namespace WDE.PacketViewer.Mcp.SniffEvents;

/// <summary>Some spells give the caster the combat flag for some seconds though it fights with nobody, e.g. one which eats a corpse. That is no fight: what it does then, it does in peace.</summary>
internal static class FightsWithoutEnemy
{
    /// <summary>The flag comes with the cast.</summary>
    private const int SameUpdateMs = 250;
    private const int LongestMs = 15_000;
    private const int FewestTimes = 3;
    /// <summary>In percent of the flags which come with the spell: beside it a creature can have a real fight.</summary>
    private const int MostTimes = 80;

    /// <param name="First">the index of the event which tells the flag</param>
    /// <param name="Last">the index of the event with which it ends, or with which the creature is out of sight</param>
    /// <param name="IsOver">the end was seen</param>
    /// <param name="IsQuiet">nobody fought</param>
    private readonly record struct Flagged(int First, int Last, bool IsOver, bool IsQuiet);

    /// <summary>Such flags get types of their own, and what comes between them is not in combat.</summary>
    /// <param name="events">of the sniff</param>
    /// <param name="melee">who hits whom</param>
    /// <param name="isCreature">whether it is the guid of a creature</param>
    /// <param name="changed">gets each event with a new type, and its old type</param>
    public static void Mark(IReadOnlyList<SniffEvent> events, MeleeLog melee, Func<string, bool> isCreature, Action<SniffEvent, SniffEventType> changed)
    {
        var bySpell = new Dictionary<(uint Entry, uint Spell), List<Flagged>>();
        for (int i = 0; i < events.Count; ++i)
            if (events[i] is { Type: SniffEventType.CombatEnter, IsOfCreature: true, Entry: { } entry } && SpellOf(events, i, isCreature) is { Spell: { } spell } cast)
                (bySpell.TryGetValue((entry, spell), out var known) ? known : bySpell[(entry, spell)] = []).Add(Follow(events, i, cast, melee));
        foreach (var flags in bySpell.Values)
        {
            var whole = flags.Where(f => f.IsOver || !f.IsQuiet).ToList();
            if (whole.Count(f => f.IsQuiet) is var quiet && (quiet < FewestTimes || !Amounts.IsAtLeast(quiet, whole.Count, MostTimes)))
                continue;
            foreach (var flag in flags.Where(f => f.IsQuiet))
            {
                Calm(events, flag.First, flag.Last, changed);
                if (!flag.IsOver && EndAfterAway(events, flag) is { } end)
                    Calm(events, flag.Last + 1, end, changed);
            }
        }
    }

    /// <returns>what it casts on another creature in the moment of the flag, null = nothing</returns>
    private static SniffEvent? SpellOf(IReadOnlyList<SniffEvent> events, int flag, Func<string, bool> isCreature)
    {
        var (guid, time) = (events[flag].Guid, events[flag].TimeMs);
        for (int i = events.FirstAt(time - SameUpdateMs); i < events.Count && events[i].TimeMs <= time + SameUpdateMs; ++i)
            if (events[i] is { Type: SniffEventType.SpellCast, Triggered: not true, ByPlayer: not true } cast && cast.Guid == guid &&
                (cast.Target ?? cast.Targets?.FirstOrDefault()) is { } target && target != guid && isCreature(target))
                return cast;
        return null;
    }

    private static Flagged Follow(IReadOnlyList<SniffEvent> events, int flag, SniffEvent cast, MeleeLog melee)
    {
        var (guid, start) = (events[flag].Guid!, events[flag].TimeMs);
        for (int i = events.FirstAt(start - SameUpdateMs); i < events.Count; ++i)
        {
            var e = events[i];
            if (e.TimeMs - start > LongestMs)
                break;
            if (e.Guid != guid)
            {
                if (e.Type == SniffEventType.SpellCast && e.IsOn(guid))
                    return new Flagged(flag, i, false, false);
                continue;
            }
            if (i > flag && e.Type is SniffEventType.CombatExit or SniffEventType.OutOfRange or SniffEventType.Despawn)
                return new Flagged(flag, i, e.Type == SniffEventType.CombatExit,
                    melee.FirstVictimOf(guid, start - SameUpdateMs, e.TimeMs) == null && melee.FirstAttackerOf(guid, start - SameUpdateMs, e.TimeMs) == null);
            if (e.Type is SniffEventType.AiReaction or SniffEventType.Death || e.Type == SniffEventType.SpellCast && e.Triggered != true && e.Packet != cast.Packet && i > flag)
                break;
        }
        return new Flagged(flag, flag, false, false);
    }

    /// <returns>the index of the end which comes when the creature is in sight again, null = none</returns>
    private static int? EndAfterAway(IReadOnlyList<SniffEvent> events, Flagged flag)
    {
        var guid = events[flag.First].Guid;
        for (int i = flag.Last + 1; i < events.Count && events[i].TimeMs - events[flag.First].TimeMs <= LongestMs; ++i)
            if (events[i].Guid == guid)
                switch (events[i].Type)
                {
                    case SniffEventType.CombatExit:
                        return i;
                    case SniffEventType.CombatEnter or SniffEventType.CombatFlagOfSpell or SniffEventType.AiReaction or SniffEventType.Death:
                        return null;
                }
        return null;
    }

    private static void Calm(IReadOnlyList<SniffEvent> events, int first, int last, Action<SniffEvent, SniffEventType> changed)
    {
        var guid = events[last].Guid;
        for (int i = first; i <= last; ++i)
        {
            var e = events[i];
            if (e.Guid != guid)
                continue;
            if (e.InCombat == true)
                e.InCombat = null;
            var type = e.Type switch { SniffEventType.CombatEnter => SniffEventType.CombatFlagOfSpell, SniffEventType.CombatExit => SniffEventType.CombatFlagEnd, _ => e.Type };
            if (type == e.Type)
                continue;
            var old = e.Type;
            e.Type = type;
            changed(e, old);
        }
    }
}
