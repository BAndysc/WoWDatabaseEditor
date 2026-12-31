using System;
using System.Collections.Generic;
using WDE.Common.Services;
using WDE.PacketViewer.Extraction.Drafts;
using WDE.PacketViewer.Extraction.Verification;
using WDE.PacketViewer.Mcp.SniffEvents;
using WowPacketParser.Proto;

namespace WDE.PacketViewer.Extraction.Combat;

/// <summary>Tells the creatures of one sniff which spells hit them. The events have to come in the order of time.</summary>
/// <param name="objects">of the sniff, by their guids</param>
/// <param name="reactionsOf">null = the creatures of the entry are not observed</param>
/// <param name="spells">how fast their missiles are</param>
/// <param name="withPlayers">the spells of players count, too: in fights they hit all the time</param>
internal sealed class SpellHitObserver(IReadOnlyDictionary<string, SniffObjectInfo> objects, Func<uint, SpellReactions?> reactionsOf, IDbcSpellService spells, bool withPlayers)
{
    /// <summary>From the click of a player to the spell which it casts.</summary>
    private const int ClickMs = 1000;

    /// <summary>When a player clicked them, the click casts a spell on them.</summary>
    private readonly Dictionary<string, long> clicked = new();
    /// <summary>The item which a player used last: its spell comes a little later, after its cast bar.</summary>
    private SniffEvent? usedItem;
    private const int ItemMs = 12000;
    /// <summary>They run no scripts: what a corpse casts is done by the spell of the player.</summary>
    private readonly HashSet<string> dead = new();
    /// <summary>The last event of each creature which tells where it is.</summary>
    private readonly Dictionary<string, SniffEvent> places = new();
    private const int MillisecondsInSecond = 1000;

    public void Add(SniffEvent e)
    {
        if (e is { IsOfCreature: true, Guid: { } moved } && ActorWay.IsWay(e))
            places[moved] = e;
        if (e is { Spell: { } any, Type: SniffEventType.SpellCast or SniffEventType.AuraApplied })
            NoteAll(e, any);
        switch (e)
        {
            case { Type: SniffEventType.Death, Guid: { } killed }:
                dead.Add(killed);
                break;
            case { Type: SniffEventType.Spawn, Guid: { } alive }:
                dead.Remove(alive);
                break;
            case { Type: SniffEventType.PlayerSpellClick, IsOfCreature: true, Guid: { } creature }:
                clicked[creature] = e.TimeMs;
                break;
            case { Type: SniffEventType.PlayerUseItem }:
                usedItem = e;
                break;
            case { Type: SniffEventType.SpellCast, IsOfCreature: true, Spell: { } spell, ByPlayer: not true }:
                if (e.Targets != null)
                    foreach (var target in e.Targets)
                        AddHit(e, target, spell);
                else if (e.Target != null)
                    AddHit(e, e.Target, spell);
                break;
            // (who cast it was out of sight, or it goes on hitting others. The aura of a missile comes when that arrives, its cast tells when)
            case { Type: SniffEventType.AuraApplied, IsOfCreature: true, Guid: { } got, Spell: { } aura, Target: { } caster } when got != caster && objects.TryGetValue(caster, out var by)
                && by.IsCreature && spells.GetMissileSpeed(aura) is not > 0 && objects.TryGetValue(got, out var withAura):
                reactionsOf(withAura.Entry)?.AddHit(got, aura, e.TimeMs);
                break;
            case { Type: SniffEventType.SpellCast, IsOfCreature: false, Spell: { } ofPlayer }:
                if (e.Target is { } main && clicked.Remove(main, out var time) && e.TimeMs - time <= ClickMs && objects.TryGetValue(main, out var clickedOne))
                    reactionsOf(clickedOne.Entry)?.AddClick(main, ofPlayer, e.TimeMs);
                else if (usedItem?.Spell == ofPlayer && e.TimeMs - usedItem.TimeMs <= ItemMs)
                    AddItem(e, ofPlayer);
                else if (withPlayers && e is { ObjectType: UniversalHighGuid.Player, InCombat: not true })
                    foreach (var hitOne in e.Targets ?? (e.Target != null ? [e.Target] : []))
                        if (!dead.Contains(hitOne) && objects.TryGetValue(hitOne, out var hit))
                            reactionsOf(hit.Entry)?.AddHitOfPlayer(hitOne, ofPlayer, e.TimeMs, FlightOf(e, hitOne, ofPlayer));
                break;
        }
    }

    private void AddItem(SniffEvent cast, uint spell)
    {
        var speed = spells.GetMissileSpeed(spell);
        foreach (var target in cast.Targets ?? (cast.Target != null ? [cast.Target] : []))
            if (!dead.Contains(target) && objects.TryGetValue(target, out var hit))
                reactionsOf(hit.Entry)?.AddItem(target, spell, cast.TimeMs, speed > 0 ? null : 0,
                    speed > 0 && spells.GetSpellRange(spell) is { } range ? (long)(range.Max / speed * MillisecondsInSecond) : 0);
    }

    /// <summary>Also the hits which can't be told apart from an accident, e.g. the ones of players in a fight.</summary>
    private void NoteAll(SniffEvent e, uint spell)
    {
        if (e.Type == SniffEventType.AuraApplied)
            Note(e.Guid, spell);
        else if (e.Targets == null)
            Note(e.Target, spell);
        else
            foreach (var target in e.Targets)
                Note(target, spell);
    }

    private void Note(string? target, uint spell)
    {
        if (target != null && objects.TryGetValue(target, out var hit))
            reactionsOf(hit.Entry)?.Note(spell);
    }

    private void AddHit(SniffEvent cast, string target, uint spell)
    {
        if (target != cast.Guid && objects.TryGetValue(target, out var hit))
            reactionsOf(hit.Entry)?.AddHit(target, spell, cast.TimeMs, FlightOf(cast, target, spell));
    }

    /// <summary>How long the missile flies, in milliseconds. 0 = it hits at once, or nobody knows where they are.</summary>
    private long FlightOf(SniffEvent cast, string target, uint spell) =>
        spells.GetMissileSpeed(spell) is > 0 and var speed && PlaceOf(cast.Guid, cast.TimeMs) is { } from && PlaceOf(target, cast.TimeMs) is { } to
            ? (long)(from.DistanceTo(to) / speed * MillisecondsInSecond) : 0;

    private ScenePosition? PlaceOf(string? guid, long timeMs) => guid == null ? null
        : places.TryGetValue(guid, out var last) ? ActorWay.Of(last)?.PlaceAt(timeMs)
        // it comes in sight only after the cast
        : objects.TryGetValue(guid, out var info) ? ScenePosition.Of(info.FirstPosition) : null;
}
