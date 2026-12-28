using System.Collections.Generic;
using System.Linq;
using WDE.PacketViewer.Mcp.SniffEvents;
using WDE.PacketViewer.Utils;

namespace WDE.PacketViewer.Extraction;

/// <summary>Creatures which players bring along: totems, guardians and other summons of their spells. They act by
/// their spells, usually there is nothing to script for them.</summary>
public sealed class PlayerSummons
{
    private sealed class Seen
    {
        public int Count;
        public int OfPlayers;
        public bool OfOthers;
        public HashSet<uint> Spells { get; } = new();
    }

    private readonly Dictionary<uint, Seen> entries = new();

    public PlayerSummons(IEnumerable<SniffEventCollector> sniffs)
    {
        foreach (var sniff in sniffs)
        {
            var me = sniff.PlayerGuid is { } player ? player.ToHexString() : null;
            foreach (var info in sniff.Objects.Values)
                if (info.IsCreature)
                    Add(info, me);
        }
    }

    public PlayerSummons(IEnumerable<SniffObjectInfo> creatures, string? me)
    {
        foreach (var info in creatures)
            Add(info, me);
    }

    private void Add(SniffObjectInfo info, string? me)
    {
        if (!entries.TryGetValue(info.Entry, out var seen))
            seen = entries[info.Entry] = new Seen();
        seen.Count++;
        if (!info.SummonedByPlayer)
            return;
        seen.OfPlayers++;
        seen.OfOthers |= me != null && info.SummonedBy != me;
        if (info.CreatedBySpell is { } spell)
            seen.Spells.Add(spell);
    }

    /// <summary>A pet, a guardian or a totem: there is hardly anything to script for it.</summary>
    public bool IsOfClass(uint entry) => NoteOf(entry, out var ofClass) != null && ofClass;

    /// <summary>What to tell about a creature which (mostly) players summon, null = it is not such a creature.</summary>
    /// <remarks>ofClass = other players have it as well, so it is hardly the summon of a quest, which only its player sees.</remarks>
    public string? NoteOf(uint entry, out bool ofClass)
    {
        ofClass = false;
        if (!entries.TryGetValue(entry, out var seen) || seen.OfPlayers * 2 <= seen.Count)
            return null;
        ofClass = seen.OfOthers;
        var spells = seen.Spells.Count > 0 ? $" with the spell {seen.Spells.Order().ToList().First(ShownItems.InNote)}" : "";
        return seen.OfOthers
            ? $"Summoned by players{spells}: probably a pet, a guardian or a totem of a class, which acts by its spells"
            : $"Summoned by the player{spells}: a part of a quest, or a pet, a guardian or a totem of the class";
    }
}
