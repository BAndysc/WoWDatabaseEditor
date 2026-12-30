using System.Collections.Generic;
using WDE.PacketViewer.Extraction.Combat;
using WDE.PacketViewer.Mcp.SniffEvents;
using WowPacketParser.Proto;

namespace WDE.PacketViewer.Extraction.Drafts;

/// <summary>Who is fought by other players only. The server doesn't tell their credits to the player who records the sniff.</summary>
public static class StrangerFights
{
    /// <param name="events">of the whole sniff</param>
    /// <param name="melee">of the whole sniff</param>
    /// <param name="guids">the creatures to look at</param>
    /// <param name="objects">all objects of the sniff by the guid</param>
    /// <param name="player">who records the sniff</param>
    /// <returns>the creatures which somebody else fights, but not the player, nor what the player controls</returns>
    public static HashSet<string> Find(IReadOnlyList<SniffEvent> events, MeleeLog melee, IEnumerable<string> guids,
        IReadOnlyDictionary<string, SniffObjectInfo> objects, string player)
    {
        var strangers = new HashSet<string>();
        var creatures = new HashSet<string>(guids);
        var own = new HashSet<string>();
        foreach (var guid in creatures)
            if (melee.HasFoughtWith(guid, player))
                own.Add(guid);
        foreach (var e in events)
        {
            if (e is not { Type: SniffEventType.SpellCast, Guid: { } caster })
                continue;
            if (creatures.Contains(caster))
            {
                if (e.IsOn(player))
                    own.Add(caster);
                else if (e.InCombat == true && e.Target is { } victim && IsPlayer(victim))
                    strangers.Add(caster);
                continue;
            }
            // (a pet or a vehicle of the player fights for them)
            bool isOwn = caster == player || e.ByPlayer == true || objects.GetValueOrDefault(caster)?.SummonedBy == player;
            if (!isOwn && !IsPlayer(caster))
                continue;
            if (e.Target is { } target && creatures.Contains(target))
                (isOwn ? own : strangers).Add(target);
            foreach (var hit in e.Targets ?? [])
                if (creatures.Contains(hit))
                    (isOwn ? own : strangers).Add(hit);
        }
        strangers.ExceptWith(own);
        return strangers;

        bool IsPlayer(string guid) => objects.GetValueOrDefault(guid)?.ObjectType is UniversalHighGuid.Player;
    }
}
