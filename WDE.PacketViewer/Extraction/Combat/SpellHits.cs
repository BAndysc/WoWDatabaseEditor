using System;
using System.Collections.Generic;
using WDE.PacketViewer.Mcp.SniffEvents;

namespace WDE.PacketViewer.Extraction.Combat;

/// <summary>Tells the creatures of one sniff which spells hit them. The events have to come in the order of time.</summary>
/// <param name="entryOf">the entries of the creatures, by their guids</param>
/// <param name="reactionsOf">null = the creatures of the entry are not observed</param>
internal sealed class SpellHits(IReadOnlyDictionary<string, uint> entryOf, Func<uint, SpellReactions?> reactionsOf)
{
    /// <summary>From the click of a player to the spell which it casts.</summary>
    private const int ClickMs = 1000;

    /// <summary>When a player clicked them, the click casts a spell on them.</summary>
    private readonly Dictionary<string, long> clicked = new();

    public void Add(SniffEvent e)
    {
        switch (e)
        {
            case { Type: SniffEventType.PlayerSpellClick, IsOfCreature: true, Guid: { } creature }:
                clicked[creature] = e.TimeMs;
                break;
            case { Type: SniffEventType.SpellCast, IsOfCreature: true, Spell: { } spell, ByPlayer: not true }:
                if (e.Targets != null)
                    foreach (var target in e.Targets)
                        AddHit(e, target, spell);
                else if (e.Target != null)
                    AddHit(e, e.Target, spell);
                break;
            case { Type: SniffEventType.SpellCast, IsOfCreature: false, Spell: { } ofPlayer, Target: { } target }:
                if (clicked.Remove(target, out var time) && e.TimeMs - time <= ClickMs && entryOf.TryGetValue(target, out var entry))
                    reactionsOf(entry)?.AddClick(target, ofPlayer, e.TimeMs);
                break;
        }
    }

    private void AddHit(SniffEvent cast, string target, uint spell)
    {
        if (target != cast.Guid && entryOf.TryGetValue(target, out var entry))
            reactionsOf(entry)?.AddHit(target, spell, cast.TimeMs);
    }
}
