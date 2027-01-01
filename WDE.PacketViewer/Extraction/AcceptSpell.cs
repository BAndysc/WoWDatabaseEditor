using System.Collections.Generic;
using System.Linq;
using WDE.PacketViewer.Mcp.SniffEvents;
using WDE.PacketViewer.Utils;

namespace WDE.PacketViewer.Extraction;

/// <summary>What the giver of a quest cast on the player when the quest was accepted, or the player on themselves: the server does that with spells which only have the caster as the target.</summary>
/// <param name="Accept">of the quest</param>
/// <param name="Cast">of the giver, or of the player</param>
internal readonly record struct AcceptSpell(SniffEvent Accept, SniffEvent Cast)
{
    /// <summary>The player casts it, not the giver.</summary>
    public bool IsByPlayer => Cast.Guid != Accept.Guid;

    /// <summary>From the accept to the cast: the core casts it in the same moment, only the packets can wait.</summary>
    private const int AtOnceMs = 1000;
    /// <summary>The player casts more than a creature does.</summary>
    private const int OfPlayerMs = 500;

    public uint Quest => Accept.Quest!.Value;
    public uint Spell => Cast.Spell!.Value;

    /// <summary>The player gets an item with the quest: the spell can be the one of the item.</summary>
    public bool ComesWithItem { get; init; }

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
            SniffEvent? ofGiver = null, ofPlayer = null;
            for (var j = i + 1; j < events.Count && ofGiver == null && events[j].TimeMs - accept.TimeMs <= AtOnceMs; ++j)
                if (events[j] is { Type: SniffEventType.SpellCast, Spell: not null } cast && cast.IsOn(player))
                {
                    if (cast.Guid == giver)
                        ofGiver = cast;
                    else if (cast.Guid == player && cast.TimeMs - accept.TimeMs <= OfPlayerMs)
                        ofPlayer ??= cast;
                }
                else if (events[j].Type is SniffEventType.QuestAccept or SniffEventType.QuestReward or SniffEventType.PlayerUseItem)
                    break;
            if (ofGiver != null)
            {
                if (!CastsAnyway(giver, giver, ofGiver.Spell!.Value))
                    yield return new AcceptSpell(accept, ofGiver);
            }
            else if (ofPlayer != null && !CastsAnyway(player, giver, ofPlayer.Spell!.Value))
                yield return new AcceptSpell(accept, ofPlayer) { ComesWithItem = GetsItem(accept.TimeMs, ofPlayer.TimeMs + OfPlayerMs) };
        }

        bool GetsItem(long from, long until)
        {
            for (var i = events.FirstAt(from); i < events.Count && events[i].TimeMs <= until; ++i)
                if (events[i].Type == SniffEventType.ItemReceived)
                    return true;
            return false;
        }

        // (a buff of somebody who casts it on everybody)
        bool CastsAnyway(string caster, string giver, uint spell) => events.Any(e => e.Type == SniffEventType.SpellCast && e.Guid == caster && e.Spell == spell && e.IsOn(player)
            && !events.Skip(events.FirstAt(e.TimeMs - AtOnceMs)).TakeWhile(a => a.TimeMs <= e.TimeMs).Any(a => a.Type == SniffEventType.QuestAccept && a.Guid == giver));
    }
}
