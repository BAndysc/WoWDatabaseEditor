using System.Collections.Generic;
using WDE.Common.Services;
using WDE.PacketViewer.Extraction.Extractors;
using WDE.PacketViewer.Mcp.SniffEvents;

namespace WDE.PacketViewer.Extraction.Drafts;

internal readonly record struct EndedAura(int Packet, string Owner, uint Spell);

/// <summary>The auras which an actor gave itself for as long as it wants, or until somebody wakes it: a step of the script takes them away again.</summary>
internal static class SceneAuras
{
    /// <param name="events">of the sniff</param>
    /// <param name="actors">the guids</param>
    /// <param name="fromPacket">the first of the scene</param>
    /// <param name="toPacket">the last of the scene</param>
    /// <param name="spells">of the client</param>
    /// <returns>the ends of such auras which nothing else explains. (one packet can end other auras as well)</returns>
    public static HashSet<EndedAura> EndedByScript(IReadOnlyList<SniffEvent> events, IReadOnlySet<string> actors, int fromPacket, int toPacket, IDbcSpellService spells)
    {
        var ended = new HashSet<EndedAura>();
        var cast = new HashSet<(string Caster, uint Spell)>();
        // when they end alone, null = never
        var active = new Dictionary<(string Owner, uint Spell), long?>();
        var seenSince = new Dictionary<string, long>();
        for (int i = 0; i < events.Count && events[i].Packet <= toPacket; ++i)
        {
            if (events[i] is { Type: SniffEventType.InRange, Guid: { } arrived })
                seenSince[arrived] = events[i].TimeMs;
            if (events[i] is not { Guid: { } guid, Spell: { } spell } e || !actors.Contains(guid))
                continue;
            switch (e.Type)
            {
                case SniffEventType.SpellCast or SniffEventType.SpellCastStart when e.ByPlayer != true:
                    cast.Add((guid, spell));
                    break;
                case SniffEventType.AuraApplied when e.Target == null || e.Target == guid:
                    active[(guid, spell)] = e.TimeMs + (e.DurationMs ?? (spells.HasEnd(spell) ? (long?)spells.GetSpellDuration(spell)!.Value.TotalMilliseconds : null));
                    // it was on it before anybody saw the cast
                    if (seenSince.TryGetValue(guid, out var since) && e.TimeMs - since <= SceneBuilder.SameMomentMs)
                        cast.Add((guid, spell));
                    break;
                case SniffEventType.AuraRemoved when active.Remove((guid, spell), out var end) && cast.Contains((guid, spell)) && e.Packet >= fromPacket && IsOfScript(events, i, end, spells):
                    ended.Add(new EndedAura(e.Packet, guid, spell));
                    break;
            }
        }
        return ended;
    }

    /// <summary>One with an end (null = it has none) can also be taken off by anything else: only an answer to a spell is sure.</summary>
    private static bool IsOfScript(IReadOnlyList<SniffEvent> events, int removed, long? end, IDbcSpellService spells) =>
        (end is not { } alone || alone - events[removed].TimeMs > SceneBuilder.SameMomentMs && IsHitForScripts(events, removed, spells)) && !IsExplained(events, removed, spells);

    private static bool IsHitForScripts(IReadOnlyList<SniffEvent> events, int removed, IDbcSpellService spells)
    {
        var end = events[removed];
        for (int i = events.FirstAt(end.TimeMs - SceneBuilder.SameMomentMs); i < removed; ++i)
            if (events[i] is { Type: SniffEventType.SpellCast, Spell: { } spell } hit && hit.Guid != end.Guid && hit.IsOn(end.Guid!) && spells.DoesNothingAlone(spell))
                return true;
        return false;
    }

    /// <summary>It dies, fights or goes away, a spell of somebody else does it, or a channel ends with the next cast or the next step of the feet.</summary>
    private static bool IsExplained(IReadOnlyList<SniffEvent> events, int removed, IDbcSpellService spells)
    {
        var end = events[removed];
        var isChannel = spells.IsChannel(end.Spell!.Value);
        for (int i = events.FirstAt(end.TimeMs - SceneBuilder.SameMomentMs); i < events.Count && events[i].TimeMs <= end.TimeMs + SceneBuilder.SameMomentMs; ++i)
        {
            var e = events[i];
            if (e.Guid == end.Guid
                    // (the script which turns it into another one lets it fight as well)
                    ? e.Type == SniffEventType.CombatEnter && !BecomesAnother(events, e) || e.Type is SniffEventType.Death or SniffEventType.CombatExit or SniffEventType.Despawn or SniffEventType.OutOfRange
                      || isChannel && e.Type is SniffEventType.Move or SniffEventType.Jump or SniffEventType.SpellCast or SniffEventType.SpellCastStart
                    : e.Type == SniffEventType.SpellCast && e.IsOn(end.Guid!) && !spells.DoesNothingAlone(e.Spell ?? 0) && !spells.OnlyHeals(e.Spell ?? 0))
                return true;
        }
        return false;
    }

    private static bool BecomesAnother(IReadOnlyList<SniffEvent> events, SniffEvent moment)
    {
        for (int i = events.FirstAt(moment.TimeMs - SceneBuilder.SameMomentMs); i < events.Count && events[i].TimeMs <= moment.TimeMs + SceneBuilder.SameMomentMs; ++i)
            if (events[i].Type == SniffEventType.EntryChanged && events[i].Guid == moment.Guid)
                return true;
        return false;
    }
}
