using System.Collections.Generic;
using WDE.Common.Services;
using WDE.PacketViewer.Extraction.Drafts;
using WDE.PacketViewer.Extraction.Extractors;
using WDE.PacketViewer.Mcp.SniffEvents;

namespace WDE.PacketViewer.Extraction.Verification;

/// <summary>The events which the spells of players send: a script of such an event has the player as its source.</summary>
public sealed class PlayerEvents
{
    public static readonly PlayerEvents None = new();
    private readonly Dictionary<uint, uint> spellOf = new();

    public static PlayerEvents Of(IReadOnlyList<SniffEvent> events, IDbcSpellService spells)
    {
        var result = new PlayerEvents();
        var known = new HashSet<uint>();
        foreach (var e in events)
            if (SceneTrigger.IsSpellOfPlayer(e) && known.Add(e.Spell!.Value) && spells.EventOf(e.Spell.Value) is { } sent)
                result.spellOf.TryAdd(sent, e.Spell.Value);
        return result;
    }

    /// <returns>null = no player of the sniff sends the event</returns>
    public uint? SpellOf(long id) => spellOf.TryGetValue((uint)id, out var spell) ? spell : null;
}
