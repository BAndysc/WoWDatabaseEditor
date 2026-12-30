using System.Collections.Generic;
using WDE.Common.Services;
using WDE.PacketViewer.Extraction.Extractors;
using WDE.PacketViewer.Mcp.SniffEvents;

namespace WDE.PacketViewer.Extraction.Drafts;

internal readonly record struct EndedAura(int Packet, string Owner, uint Spell);

/// <summary>The auras which an actor gave itself for as long as it wants: a step of the script takes them away again.</summary>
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
        var active = new HashSet<(string Owner, uint Spell)>();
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
                case SniffEventType.AuraApplied when e.DurationMs == null && !spells.HasEnd(spell) && (e.Target == null || e.Target == guid):
                    active.Add((guid, spell));
                    // it was on it before anybody saw the cast
                    if (seenSince.TryGetValue(guid, out var since) && e.TimeMs - since <= SceneBuilder.SameMomentMs)
                        cast.Add((guid, spell));
                    break;
                case SniffEventType.AuraRemoved when active.Remove((guid, spell)) && cast.Contains((guid, spell)) && e.Packet >= fromPacket && !IsExplained(events, i, spells):
                    ended.Add(new EndedAura(e.Packet, guid, spell));
                    break;
            }
        }
        return ended;
    }

    /// <summary>It dies, fights or goes away, somebody hits it, or a channel ends with the next cast or the next step of the feet.</summary>
    private static bool IsExplained(IReadOnlyList<SniffEvent> events, int removed, IDbcSpellService spells)
    {
        var end = events[removed];
        var isChannel = spells.IsChannel(end.Spell!.Value);
        for (int i = events.FirstAt(end.TimeMs - SceneBuilder.SameMomentMs); i < events.Count && events[i].TimeMs <= end.TimeMs + SceneBuilder.SameMomentMs; ++i)
        {
            var e = events[i];
            if (e.Guid == end.Guid
                    ? e.Type is SniffEventType.Death or SniffEventType.CombatEnter or SniffEventType.CombatExit or SniffEventType.Despawn or SniffEventType.OutOfRange
                      || isChannel && e.Type is SniffEventType.Move or SniffEventType.Jump or SniffEventType.SpellCast or SniffEventType.SpellCastStart
                    : e.Type == SniffEventType.SpellCast && e.IsOn(end.Guid!))
                return true;
        }
        return false;
    }
}
