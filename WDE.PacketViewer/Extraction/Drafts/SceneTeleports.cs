using System.Collections.Generic;
using WDE.Common.Services;
using WDE.PacketViewer.Extraction.Extractors;
using WDE.PacketViewer.Extraction.Verification;
using WDE.PacketViewer.Mcp.SniffEvents;

namespace WDE.PacketViewer.Extraction.Drafts;

/// <summary>The player is set somewhere else in a scene, and no spell does it.</summary>
public static class SceneTeleports
{
    private const int SameMomentMs = 100;

    /// <param name="events">of the sniff</param>
    /// <param name="fromPacket">the first packet of the scene</param>
    /// <param name="toPacket">the last packet of the scene</param>
    /// <param name="startMs">when the draft starts in the sniff</param>
    /// <param name="spells">to know the ones which teleport</param>
    public static IEnumerable<string> NotesOf(IReadOnlyList<SniffEvent> events, int fromPacket, int toPacket, long startMs, IDbcSpellService spells)
    {
        for (int i = events.FirstOfPacket(fromPacket); i < events.Count && events[i].Packet <= toPacket; ++i)
            if (events[i] is { Type: SniffEventType.PlayerTeleported } teleport && ScenePosition.Of(teleport.Position) is { } place && !IsBySpell(events, i, spells))
                yield return $"The player is teleported to {place}{(teleport.Orientation is { } facing ? $", facing {facing:0.##}," : "")} on map {teleport.Map} at {teleport.TimeMs - startMs} ms (packet {teleport.Packet}), and no spell of the sniff does it. " +
                    "The draft has no step for that: the script has to teleport the player, unless the player used a portal or an area trigger";
    }

    private static bool IsBySpell(IReadOnlyList<SniffEvent> events, int teleport, IDbcSpellService spells)
    {
        for (int i = events.FirstAt(events[teleport].TimeMs - SameMomentMs); i < events.Count && events[i].TimeMs <= events[teleport].TimeMs + SameMomentMs; ++i)
            if (events[i] is { Type: SniffEventType.SpellCast, Spell: { } spell } && (spells.TeleportsSomebody(spell) || spells.MovesCaster(spell)))
                return true;
        return false;
    }
}
