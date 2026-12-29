using System.Collections.Generic;
using System.Linq;
using WDE.Common.Services;
using WDE.PacketViewer.Mcp.SniffEvents;
using WDE.PacketViewer.Utils;

namespace WDE.PacketViewer.Extraction;

/// <summary>What a creature is which players summon.</summary>
public enum PlayerSummonKind
{
    /// <summary>A part of a quest, or of a class.</summary>
    Unclear,
    /// <summary>Other players have it as well, so it is hardly the summon of a quest, which only its player sees.</summary>
    ProbablyOfClass,
    /// <summary>A spell of a class summons it.</summary>
    OfClass
}

/// <param name="Kind">whose it is</param>
/// <param name="Note">for the reader</param>
public readonly record struct PlayerSummon(PlayerSummonKind Kind, string Note)
{
    /// <summary>A pet, a guardian or a totem: there is hardly anything to script for it.</summary>
    public bool IsOfClass => Kind != PlayerSummonKind.Unclear;
}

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
    private readonly IDbcSpellService spells;

    public PlayerSummons(IEnumerable<SniffEventCollector> sniffs, IDbcSpellService spells)
    {
        this.spells = spells;
        foreach (var sniff in sniffs)
        {
            var me = sniff.PlayerGuid is { } player ? player.ToHexString() : null;
            foreach (var info in sniff.Objects.Values)
                if (info.IsCreature)
                    Add(info, me);
        }
    }

    public PlayerSummons(IEnumerable<SniffObjectInfo> creatures, string? me, IDbcSpellService spells)
    {
        this.spells = spells;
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

    /// <returns>null = players don't summon it, or not most of them</returns>
    public PlayerSummon? Of(uint entry)
    {
        if (!entries.TryGetValue(entry, out var seen) || seen.OfPlayers * 2 <= seen.Count)
            return null;
        var with = seen.Spells.Count > 0 ? $" with the spell {seen.Spells.Order().ToList().First(ShownItems.InNote)}" : "";
        if (seen.Spells.Any(s => spells.GetSpellFamily(s).IsOfClass()))
            return new PlayerSummon(PlayerSummonKind.OfClass, $"Summoned by players{with}, a spell of a class: it is a pet, a guardian or a totem, which acts by its spells");
        return seen.OfOthers
            ? new PlayerSummon(PlayerSummonKind.ProbablyOfClass, $"Summoned by players{with}: probably a pet, a guardian or a totem of a class, which acts by its spells")
            : new PlayerSummon(PlayerSummonKind.Unclear, $"Summoned by the player{with}: a part of a quest, or a pet, a guardian or a totem of the class");
    }
}
