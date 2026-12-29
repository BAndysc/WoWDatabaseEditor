using System;
using System.Collections.Generic;
using WDE.Common.Services;
using WDE.PacketViewer.Extraction.Drafts.Models;
using WDE.PacketViewer.Extraction.Extractors;
using WDE.PacketViewer.Extraction.Verification;

namespace WDE.PacketViewer.Extraction.Drafts;

/// <summary>A spell in a list: how it is cast.</summary>
internal readonly record struct ListedSpell(uint Spell, SpellListTarget Target, SpellListFlags Flags, TimeRange First, TimeRange Repeat)
{
    public CreatureSpellListRow At(long list, int position, string comment) => new()
    {
        Id = list, Position = position, SpellId = Spell, TargetId = Target, Flags = Flags, InitialMin = First.Min, InitialMax = First.Max, RepeatMin = Repeat.Min, RepeatMax = Repeat.Max, Comments = comment
    };
}

/// <summary>Translates between events of EventAI and spell lists.</summary>
internal static class SpellListSpells
{
    /// <summary>What an event of a list can have. All others change when it is cast.</summary>
    private const EventAiEventFlags OrdinaryFlags = EventAiEventFlags.Repeatable | EventAiEventFlags.CombatAction | EventAiEventFlags.RandomAction;
    /// <summary>The server looks into the list so often, in milliseconds.</summary>
    private const int UpdateMs = 1200;
    /// <summary>The pauses of what is cast all the time differ by at most this: more is a timer.</summary>
    private const int ChainSpreadMs = 2 * UpdateMs;
    /// <summary>Whoever is farther away is not in melee.</summary>
    private const int MeleeRange = 5;
    /// <summary>The targets of the lists know only a few amounts of lost health. So much more or less is the same.</summary>
    private const int SameHealthPct = 5;

    /// <param name="e">of the script</param>
    /// <param name="spells">the client data</param>
    /// <param name="hasRangedMode">of the script. Without it the server takes 50 % off the chance of the main spell: it is an ordinary one then</param>
    /// <returns>null = only a script can do it</returns>
    public static ListedSpell? Of(EventAiEvent e, IDbcSpellService spells, bool hasRangedMode)
    {
        if (e.Actions is not [{ Id: EventAiActionType.Cast } action] || e.Chance is not (null or EventAiEvent.Always) || e.PhaseMask is not (null or 0) || ((e.Flags ?? 0) & ~OrdinaryFlags) != 0)
            return null;
        if (ScriptedSpells.Read(e, action) is not { RepeatMax: > 0, CastFlags: 0 } cast || cast.FirstMin > cast.FirstMax || cast.RepeatMin > cast.RepeatMax || !CanBeListed(cast.Spell, spells))
            return null;
        if (TargetOf(cast, spells) is not { } target)
            return null;
        // the chance of the list makes the pauses of what is cast again and again
        var isMain = cast.IsMainSpell && hasRangedMode;
        var isCastAllTheTime = isMain && spells.CastTimeOf(cast.Spell) is >= UpdateMs and var castTime && cast.RepeatMin <= castTime + UpdateMs && cast.RepeatMax - cast.RepeatMin <= ChainSpreadMs;
        return new ListedSpell(cast.Spell, target, isMain ? SpellListFlags.RangedAction : SpellListFlags.None, new TimeRange(cast.FirstMin, cast.FirstMax),
            isCastAllTheTime ? default : new TimeRange(cast.RepeatMin, cast.RepeatMax));
    }

    /// <summary>The server skips the spells which the client data keeps from the AI.</summary>
    private static bool CanBeListed(uint spell, IDbcSpellService spells) => !spells.Exists(spell) || spells.SpellCount == 0 ||
        !spells.GetAttributes<SpellAttr1>(spell).HasFlag(SpellAttr1.NoAutoCastAi) && !spells.GetAttributes<SpellAttr0>(spell).HasFlag(SpellAttr0.Passive);

    private static SpellListTarget? TargetOf(CombatSpell cast, IDbcSpellService spells) => cast switch
    {
        { Cast: CombatCast.Timed, Target: CombatTarget.Victim } => cast.NeedsNoAura ? SpellListTarget.VictimWithoutAura : SpellListTarget.Victim,
        { Cast: CombatCast.Timed, Target: CombatTarget.RandomEnemy } => cast.NeedsNoAura ? SpellListTarget.RandomPlayerWithoutAura : SpellListTarget.RandomPlayer,
        { Cast: CombatCast.Timed, Target: CombatTarget.RandomEnemyButVictim } => cast.NeedsNoAura ? SpellListTarget.RandomPlayerNotTopWithoutAura : SpellListTarget.RandomPlayerNotTop,
        { Cast: CombatCast.Timed, Target: CombatTarget.Self } => !cast.NeedsNoAura || EndsBefore(cast, spells) ? SpellListTarget.Self : null,
        { Cast: CombatCast.Range, Target: CombatTarget.Victim, NeedsNoAura: false } => TargetInRange(cast, spells),
        { Cast: CombatCast.FriendWithoutBuff, Target: CombatTarget.Friend } => SpellListTarget.FriendWithoutBuff,
        { Cast: CombatCast.HurtFriend, Target: CombatTarget.Friend, HealthPct: > 0 } => FriendWhoLost(EventAiEvent.Always - cast.HealthPct),
        _ => null
    };

    /// <summary>The aura is gone when the spell comes again.</summary>
    private static bool EndsBefore(CombatSpell cast, IDbcSpellService spells) => spells.Exists(cast.Spell) && spells.GetSpellDuration(cast.Spell) is { } duration && duration.TotalMilliseconds <= cast.RepeatMin;

    /// <summary>A list has no distance, but the spell itself has one.</summary>
    private static SpellListTarget? TargetInRange(CombatSpell cast, IDbcSpellService spells)
    {
        var ownMin = spells.Exists(cast.Spell) ? spells.GetSpellRange(cast.Spell)?.Min ?? 0 : 0;
        return cast.RangeMin <= MathF.Ceiling(ownMin) ? SpellListTarget.Victim
            : cast.RangeMin <= MeleeRange ? SpellListTarget.VictimNotInMelee : null;
    }

    private static SpellListTarget? FriendWhoLost(int pct) => pct switch
    {
        >= 10 - SameHealthPct and <= 10 + SameHealthPct => SpellListTarget.FriendLost10,
        >= 25 - SameHealthPct and <= 25 + SameHealthPct => SpellListTarget.FriendLost25,
        >= 50 - SameHealthPct and <= 50 + SameHealthPct => SpellListTarget.FriendLost50,
        >= 75 - SameHealthPct and <= 75 + SameHealthPct => SpellListTarget.FriendLost75,
        >= 90 - SameHealthPct and <= 90 + SameHealthPct => SpellListTarget.FriendLost90,
        _ => null
    };

    /// <summary>The row as an event, to correct it like one.</summary>
    /// <returns>null = it is for friends, or <see cref="Read"/> can't tell</returns>
    public static EventAiEvent? AsEvent(CreatureSpellListRow row)
    {
        if (Read(row) is not { Cast: CombatCast.Timed or CombatCast.Range } cast)
            return null;
        var isTimer = cast.Cast == CombatCast.Timed;
        ScriptParameters times = isTimer ? [cast.FirstMin, cast.FirstMax, cast.RepeatMin, cast.RepeatMax] : [cast.RangeMin, cast.RangeMax, cast.RepeatMin, cast.RepeatMax];
        var flags = (cast.IsMainSpell ? EventAiCastFlags.MainSpell : 0) | (cast.NeedsNoAura ? EventAiCastFlags.AuraNotPresent : 0);
        return new EventAiEvent
        {
            Id = isTimer ? EventAiEventType.TimerInCombat : EventAiEventType.Range, Flags = EventAiEventFlags.Repeatable | EventAiEventFlags.CombatAction, Params = times,
            Actions = [new EventAiAction(EventAiActionType.Cast, [cast.Spell, (long)ToEventTarget(cast.Target), (long)flags])]
        };
    }

    public static EventAiTarget ToEventTarget(CombatTarget target) => target switch
    {
        CombatTarget.Self => EventAiTarget.Self,
        CombatTarget.Friend => EventAiTarget.EventTarget,
        CombatTarget.RandomEnemy => EventAiTarget.Random,
        CombatTarget.RandomEnemyButVictim => EventAiTarget.RandomNotTop,
        _ => EventAiTarget.Victim
    };

    /// <summary>How the row casts, as far as a sniff can show it.</summary>
    /// <returns>null = a condition or a chance has a say in it, or the cooldown of the spell</returns>
    public static CombatSpell? Read(CreatureSpellListRow row)
    {
        if (row.CombatCondition is not (CreatureSpellListRow.NoCondition or 0) || row.RepeatMax == 0 || row.Flags.HasFlag(SpellListFlags.SupportAction))
            return null;
        var cast = new CombatSpell
        {
            Spell = row.SpellId, Cast = CombatCast.Timed, Target = CombatTarget.Victim, IsMainSpell = row.Flags.HasFlag(SpellListFlags.RangedAction),
            FirstMin = row.InitialMin, FirstMax = row.InitialMax, RepeatMin = row.RepeatMin, RepeatMax = row.RepeatMax
        };
        return row.TargetId switch
        {
            SpellListTarget.Self => cast with { Target = CombatTarget.Self },
            SpellListTarget.VictimWithoutAura => cast with { NeedsNoAura = true },
            SpellListTarget.VictimNotInMelee => cast with { Cast = CombatCast.Range, RangeMin = MeleeRange, RangeMax = SceneStep.UsualSearch },
            SpellListTarget.RandomPlayer => cast with { Target = CombatTarget.RandomEnemy },
            SpellListTarget.RandomPlayerWithoutAura => cast with { Target = CombatTarget.RandomEnemy, NeedsNoAura = true },
            SpellListTarget.RandomPlayerNotTop => cast with { Target = CombatTarget.RandomEnemyButVictim },
            SpellListTarget.RandomPlayerNotTopWithoutAura => cast with { Target = CombatTarget.RandomEnemyButVictim, NeedsNoAura = true },
            SpellListTarget.FriendWithoutBuff or SpellListTarget.FriendWithoutBuffNotSelf => cast with { Cast = CombatCast.FriendWithoutBuff, Target = CombatTarget.Friend },
            // the server skips it as long as the enemy is out of its reach
            SpellListTarget.Victim when row.InitialMax == 0 => cast with { Cast = CombatCast.Range, RangeMax = SceneStep.UsualSearch },
            _ when LostHealth(row.TargetId) is { } lost => cast with { Cast = CombatCast.HurtFriend, Target = CombatTarget.Friend, HealthPct = EventAiEvent.Always - lost },
            _ => cast
        };
    }

    /// <summary>The target of the row is one which <see cref="Read"/> tells.</summary>
    public static bool IsKnown(SpellListTarget target) => target is SpellListTarget.Victim or SpellListTarget.Self or SpellListTarget.VictimWithoutAura or SpellListTarget.VictimNotInMelee or SpellListTarget.RandomPlayer
        or SpellListTarget.RandomPlayerWithoutAura or SpellListTarget.RandomPlayerNotTop or SpellListTarget.RandomPlayerNotTopWithoutAura or SpellListTarget.FriendWithoutBuff or SpellListTarget.FriendWithoutBuffNotSelf
        || LostHealth(target) != null;

    /// <summary>The server never chooses creatures for it.</summary>
    public static bool IsRandomPlayer(this SpellListTarget target) => target is SpellListTarget.RandomPlayer or SpellListTarget.RandomPlayerWithoutAura
        or SpellListTarget.RandomPlayerNotTop or SpellListTarget.RandomPlayerNotTopWithoutAura;

    private static int? LostHealth(SpellListTarget target) => target switch
    {
        SpellListTarget.FriendLost10 or SpellListTarget.FriendLost10NotSelf => 10,
        SpellListTarget.FriendLost25 or SpellListTarget.FriendLost25NotSelf => 25,
        SpellListTarget.FriendLost50 or SpellListTarget.FriendLost50NotSelf => 50,
        SpellListTarget.FriendLost75 or SpellListTarget.FriendLost75NotSelf => 75,
        SpellListTarget.FriendLost90 or SpellListTarget.FriendLost90NotSelf => 90,
        _ => null
    };

    public static string Describe(this SpellListTarget target) => target switch
    {
        SpellListTarget.Self => "self",
        SpellListTarget.VictimWithoutAura => "current without the aura",
        SpellListTarget.VictimNotInMelee => "current not in melee",
        SpellListTarget.RandomPlayer or SpellListTarget.RandomPlayerWithoutAura => "random player",
        SpellListTarget.RandomPlayerNotTop or SpellListTarget.RandomPlayerNotTopWithoutAura => "random player non tank",
        SpellListTarget.FriendWithoutBuff or SpellListTarget.FriendWithoutBuffNotSelf => "friend missing buff",
        _ when LostHealth(target) is { } lost => $"friend missing {lost}%",
        _ => "current"
    };
}
