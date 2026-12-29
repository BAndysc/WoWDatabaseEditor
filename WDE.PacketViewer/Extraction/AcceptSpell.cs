using System.Collections.Generic;
using System.Linq;
using WDE.PacketViewer.Mcp.SniffEvents;
using WDE.PacketViewer.Utils;

namespace WDE.PacketViewer.Extraction;

/// <summary>What the giver of a quest cast on the player when the quest was accepted.</summary>
/// <param name="Accept">of the quest</param>
/// <param name="Cast">of the giver</param>
internal readonly record struct AcceptSpell(SniffEvent Accept, SniffEvent Cast)
{
    /// <summary>From the accept to the cast: the core casts it in the same moment, only the packets can wait.</summary>
    private const int AtOnceMs = 1000;

    public uint Quest => Accept.Quest!.Value;
    public uint Spell => Cast.Spell!.Value;

    public static IEnumerable<AcceptSpell> Find(SniffEventCollector sniff) => sniff.PlayerGuid is { } player ? Find(sniff.Events, player.ToHexString()) : [];

    /// <summary>The spell gives an aura to the player, directly or through what it casts.</summary>
    public bool Gives(uint aura, SniffEventCollector sniff)
    {
        if (sniff.PlayerGuid is not { } guid)
            return false;
        var player = guid.ToHexString();
        for (var i = sniff.Events.FirstAt(Cast.TimeMs); i < sniff.Events.Count && sniff.Events[i].TimeMs - Cast.TimeMs <= AtOnceMs / 2; ++i)
            if (sniff.Events[i] is { Type: SniffEventType.AuraApplied } applied && applied.Spell == aura && applied.Guid == player && applied.Packet > Cast.Packet)
                return true;
        return false;
    }

    /// <param name="events">of a sniff, in the order of time</param>
    /// <param name="player">guid of who recorded it</param>
    public static IEnumerable<AcceptSpell> Find(IReadOnlyList<SniffEvent> events, string player)
    {
        for (var i = 0; i < events.Count; ++i)
        {
            if (events[i] is not { Type: SniffEventType.QuestAccept, Quest: not null, Guid: { } giver } accept || giver == player)
                continue;
            for (var j = i + 1; j < events.Count && events[j].TimeMs - accept.TimeMs <= AtOnceMs; ++j)
                if (events[j] is { Type: SniffEventType.SpellCast, Spell: { } spell } cast && cast.Guid == giver && cast.IsOn(player))
                {
                    if (!CastsAnyway(giver, spell))
                        yield return new AcceptSpell(accept, cast);
                    break;
                }
        }

        // (a buff of somebody who casts it on everybody)
        bool CastsAnyway(string giver, uint spell) => events.Any(e => e.Type == SniffEventType.SpellCast && e.Guid == giver && e.Spell == spell && e.IsOn(player)
            && !events.Skip(events.FirstAt(e.TimeMs - AtOnceMs)).TakeWhile(a => a.TimeMs <= e.TimeMs).Any(a => a.Type == SniffEventType.QuestAccept && a.Guid == giver));
    }
}
