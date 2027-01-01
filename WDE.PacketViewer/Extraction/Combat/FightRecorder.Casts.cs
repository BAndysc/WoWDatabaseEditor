using System;
using System.Collections.Generic;
using System.Linq;
using WDE.PacketViewer.Extraction.Extractors;
using WDE.PacketViewer.Mcp.SniffEvents;

namespace WDE.PacketViewer.Extraction.Combat;

/// <summary>What a creature casts in its fights.</summary>
internal sealed partial class FightRecorder
{
    /// <summary>An aura or another spell casts them too, a script must not.</summary>
    private void AddToFight(Unit unit, Fight fight, uint entry, SniffEvent e)
    {
        if (e is not { Spell: { } spell and not CombatObserver.SpellDazed } || e.ByPlayer == true || e.WhileControlled == true)
            return;
        if (deathSpells.Contains(entry, spell))
        {
            // (the creatures among the targets are known then. Who fights with spells only has no victim)
            if (TargetOf(RecordOf(entry), e, spell) is { Guid: { } target, IsSelf: false } && (sniff.Melee.VictimAt(e.Guid!, e.TimeMs) == target || fight.Casts.Exists(c => !c.OnSelf && c.Target == target)))
                RecordOf(entry).DeathSpellsOnEnemy.Add(spell);
            return;
        }
        if (e.Triggered == true)
        {
            // only the end of the cast tells it
            if (e.Type == SniffEventType.SpellCast && unit.Started.Remove(spell) && fight.Casts.FindLastIndex(c => c.Spell == spell) is >= 0 and var wrong)
                fight.Casts.RemoveAt(wrong);
            return;
        }
        // a cast with a cast bar comes twice, at its start and when it is done. So does one which waits for the next swing
        if (e.Type == SniffEventType.SpellCast)
        {
            if (!unit.Started.Remove(spell))
                AddCast(RecordOf(entry), fight, e, spell, StartOf(unit, fight, e, spell));
            else if (fight.Casts.FindLastIndex(c => c.Spell == spell) is >= 0 and var index)
                fight.Casts[index] = WithEnd(RecordOf(entry), fight.Casts[index], e, spell);
            return;
        }
        // it is started again when it was interrupted, or when the swing it waits for doesn't come
        if (unit.Started.TryGetValue(spell, out var before) && (e.CastTimeMs == 0 || e.TimeMs - before <= RestartMs))
            return;
        unit.Started[spell] = e.TimeMs;
        AddCast(RecordOf(entry), fight, e, spell, e.TimeMs);
    }

    /// <summary>Shorter ones are e.g. a stun.</summary>
    private const int MinBreakMs = 8000;
    /// <summary>The last swing can hit after the start of the break.</summary>
    private const int SwingMs = 500;

    /// <summary>The client data has much more for some spells, which means something else.</summary>
    private const int LongestBarMs = 10000;

    /// <summary>When a cast began whose end was seen: before the player came close enough to see it, or before the fight.</summary>
    private long StartOf(Unit unit, Fight fight, SniffEvent end, uint spell) =>
        spells.CastTimeOf(spell) is > 0 and <= LongestBarMs and var bar && (end.TimeMs - unit.SeenSince <= bar + SameUpdateMs || end.TimeMs - fight.StartMs <= bar + SameUpdateMs) ? end.TimeMs - bar : end.TimeMs;

    /// <summary>With its shield it can go on to fight.</summary>
    private bool AttacksIn(FightBreak pause, Fight fight) =>
        fight.Casts.Exists(c => !c.OnSelf && c.TimeMs > pause.FromMs + SameUpdateMs && c.TimeMs < pause.ToMs - SameUpdateMs) ||
        sniff.Melee.FirstVictimOf(fight.Guid, pause.FromMs + SwingMs, pause.ToMs - SameUpdateMs) != null;

    /// <summary>One break can have several auras.</summary>
    private void KeepRealBreaks(Fight fight)
    {
        if (fight.Breaks.Count == 0)
            return;
        // (what it does several times is one of its spells)
        var repeated = fight.Breaks.CountBy(pause => pause.Spell).Where(p => p.Value > 1).Select(p => p.Key).ToHashSet();
        fight.Breaks.RemoveAll(pause => repeated.Contains(pause.Spell) || AttacksIn(pause, fight));
        FightBreak[] all = [.. fight.Breaks];
        fight.Breaks.RemoveAll(pause => Array.Exists(all, other => other != pause && other.FromMs <= pause.ToMs && pause.FromMs <= other.ToMs &&
                                                                     (other.LengthMs, other.Spell).CompareTo((pause.LengthMs, pause.Spell)) > 0));
    }

    private void AddAims(Fight fight)
    {
        for (int i = 0; i < fight.Casts.Count; ++i)
            if (fight.Casts[i] is { OnSelf: false, Target: { } target, TimeMs: var time } cast && sniff.Melee.VictimAt(fight.Guid, time) is { } victim)
                fight.Casts[i] = cast with { InMelee = target == victim && sniff.Melee.IsNextTo(fight.Guid, target, time), Aim = target != victim && !sniff.Melee.TurnsTo(fight.Guid, target, time) ? CastAim.SomebodyElse : sniff.Melee.HasSeveralEnemies(fight.Guid, time) ? CastAim.VictimOfSeveral : CastAim.Victim };
    }

    /// <summary>What hits the caster, too, is no attack.</summary>
    private static bool IsCastOnOther(SniffEvent e) => e.Type is SniffEventType.SpellCastStart or SniffEventType.SpellCast && !IsOnSelf(e) && e.Targets?.Contains(e.Guid!) != true;

    /// <summary>It is cast on a creature which nobody saw fighting with the caster: the fight can just happen to begin then.</summary>
    /// <returns>its guid, null = it is for somebody else</returns>
    private string? BystanderOf(SniffEvent e) => e.Type is SniffEventType.SpellCastStart or SniffEventType.SpellCast && e.Spell != null && IsCastOnOther(e) &&
        (e.Target ?? (e.Targets is [var only] ? only : null)) is { } target && IsCreature(target) && !sniff.Melee.HasFoughtWith(e.Guid!, target) ? target : null;

    private static bool IsOnSelf(SniffEvent cast) => cast.Target == null ? cast.Targets is not { Count: > 0 } targets || targets is [var only] && only == cast.Guid : cast.Target == cast.Guid;

    private void AddCast(CombatRecord record, Fight fight, SniffEvent e, uint spell, long startMs)
    {
        for (int i = fight.Casts.Count - 1; i >= 0 && e.TimeMs - fight.Casts[i].TimeMs < SameCastMs; --i)
            if (fight.Casts[i] is var before && before.Spell == spell)
            {
                // (more targets of one cast come without a start of their own)
                if (e.TimeMs - before.TimeMs <= SameUpdateMs && before.HasStart && e.Type == SniffEventType.SpellCastStart)
                    fight.Casts[i] = before with { IsTwice = true };
                return;
            }
        var target = TargetOf(record, e, spell);
        fight.Casts.Add(new FightCast(spell, startMs, e.Packet, e.HealthPct, target.IsSelf, e.Type != SniffEventType.SpellCast, target.Guid, target.IsCreature,
            e.CastTimeMs > 0, e.HitNobody == true, HasNoTarget: IsWithoutTarget(e), TargetHealthPct: e.TargetHealthPct, IsOfDifficulty: e.SpellOfDifficulty != null));
    }

    /// <summary>Only the end of a cast tells it.</summary>
    private static bool IsWithoutTarget(SniffEvent e) => e is { Type: SniffEventType.SpellCast, Target: null, Targets: not { Count: > 0 }, Position: null };

    /// <summary>With old clients only the end of a cast tells whom it hits.</summary>
    private FightCast WithEnd(CombatRecord record, FightCast cast, SniffEvent end, uint spell)
    {
        cast = cast with { HitNobody = cast.HitNobody || end.HitNobody == true, HasNoTarget = cast.Target == null && !cast.OnSelf && IsWithoutTarget(end) };
        if (cast.Target != null || cast.OnSelf)
            return cast;
        var target = TargetOf(record, end, spell);
        return cast with { OnSelf = target.IsSelf, Target = target.Guid, OnCreature = target.IsCreature, TargetHealthPct = end.TargetHealthPct };
    }

    /// <summary>The guid is null when there is none, or several.</summary>
    private readonly record struct CastTarget(string? Guid, bool IsSelf, bool IsCreature);

    /// <summary>The creatures among the targets are added to the record.</summary>
    private CastTarget TargetOf(CombatRecord record, SniffEvent e, uint spell)
    {
        var target = e.Target ?? (e.Targets is [var only] ? only : null);
        if (target != null && target == e.Guid)
            return new CastTarget(target, true, false);
        foreach (var other in e.Target != null ? [e.Target] : e.Targets ?? [])
            if (other != e.Guid && IsCreature(other))
            {
                var creature = entryOf[other];
                if (!record.TargetEntries.TryGetValue(spell, out var creatures))
                    creatures = record.TargetEntries[spell] = new();
                creatures.Add(creature);
            }
        return new CastTarget(target, false, target != null && IsCreature(target));
    }

    private bool IsCreature(string guid) => entryOf.TryGetValue(guid, out var entry) && database.GetCachedCreatureTemplate(entry) != null;
}
