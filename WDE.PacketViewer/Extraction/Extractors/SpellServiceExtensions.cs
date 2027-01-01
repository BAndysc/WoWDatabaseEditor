using System;
using System.Collections.Generic;
using System.Linq;
using WDE.Common.Services;
using WDE.PacketViewer.Mcp.SniffEvents;
using WDE.PacketViewer.Utils;

namespace WDE.PacketViewer.Extraction.Extractors;

internal static class SpellServiceExtensions
{
    /// <summary>For the results of tools, null = the data is there.</summary>
    public static string? WarningOfMissingData(this IDbcSpellService spells) => spells.SpellCount > 0 ? null
        : "The editor has no spell data: set the path of the client's DBC files in its settings. " +
            "Without it nothing knows which spells exist, how far they reach, whom they are for and which ones they trigger, so much more is only a guess";

    /// <summary>The spells whose names no other spell has: they have no variant for another difficulty.</summary>
    public static HashSet<uint> WithoutNamesake(this IDbcSpellService spells, IReadOnlyCollection<uint> some)
    {
        var known = some.Where(spells.Exists).ToHashSet();
        if (known.Count == 0 || spells.SpellCount == 0)
            return [];
        var names = known.ToLookup(spells.GetName);
        for (int i = 0, count = spells.SpellCount; i < count && known.Count > 0; ++i)
        {
            var other = spells.GetSpellId(i);
            foreach (var spell in names[spells.GetName(other)])
                if (spell != other)
                    known.Remove(spell);
        }
        return known;
    }

    public static IEnumerable<uint> TriggeredSpells(this IDbcSpellService spells, uint spell)
    {
        if (!spells.Exists(spell))
            yield break;
        for (int i = 0, count = spells.GetSpellEffectsCount(spell); i < count; ++i)
            if (spells.GetSpellEffectTriggerSpell(spell, i) is var triggered && triggered != 0 && triggered != spell)
                yield return triggered;
    }

    /// <summary>The aura casts the other spell again and again.</summary>
    public static bool CastsAgainAndAgain(this IDbcSpellService spells, uint aura, uint spell)
    {
        for (int i = 0, count = spells.Exists(aura) ? spells.GetSpellEffectsCount(aura) : 0; i < count; ++i)
            if (spells.GetSpellEffectTriggerSpell(aura, i) == spell && spells.GetSpellAuraType(aura, i) is SpellAuraType.PeriodicTriggerSpell
                    or SpellAuraType.PeriodicTriggerSpellFromClient or SpellAuraType.PeriodicTriggerSpellWithValue)
                return true;
        return false;
    }

    /// <summary>The innkeeper makes the inn the home of the player.</summary>
    public static bool SetsHome(this IDbcSpellService spells, uint spell) => spells.HasEffect(spell, e => e == SpellEffectType.Bind);

    /// <summary>It, or a spell which it casts, takes health from its target.</summary>
    public static bool Damages(this IDbcSpellService spells, uint spell) => spells.TriggeredSpells(spell).Prepend(spell).Any(cast =>
        spells.HasEffect(cast, e => e is SpellEffectType.InstaKill or SpellEffectType.SchoolDamage or SpellEffectType.EnvironmentalDamage or SpellEffectType.HealthLeech or SpellEffectType.WeaponDamage
            or SpellEffectType.WeaponDamageNoschool or SpellEffectType.WeaponPercentDamage or SpellEffectType.NormalizedWeaponDmg)
        || spells.HasAura(cast, a => a is SpellAuraType.PeriodicDamage or SpellAuraType.PeriodicDamagePercent or SpellAuraType.PeriodicLeech));

    /// <summary>One of its effects is left to a script of the server.</summary>
    public static bool HasEffectOfScript(this IDbcSpellService spells, uint spell) => spells.HasEffect(spell, e => e is SpellEffectType.Dummy or SpellEffectType.ScriptEffect);

    /// <summary>All of its effects are dummies: what it does only a script of the server knows.</summary>
    public static bool IsOnlyDummy(this IDbcSpellService spells, uint spell) =>
        spells.HasEffect(spell, e => e is SpellEffectType.Dummy) && !spells.HasEffect(spell, e => e is not (SpellEffectType.None or SpellEffectType.Dummy));

    /// <summary>What its effects do only a script of the server knows, or one of who is hit.</summary>
    public static bool IsOnlyForScripts(this IDbcSpellService spells, uint spell) => spells.HasEffect(spell, e => e is SpellEffectType.Dummy or SpellEffectType.ScriptEffect)
        && !spells.HasEffect(spell, e => e is not (SpellEffectType.None or SpellEffectType.Dummy or SpellEffectType.ScriptEffect));

    /// <summary>Without a script nothing comes of it: no effect does anything, and no aura but a dummy.</summary>
    public static bool DoesNothingAlone(this IDbcSpellService spells, uint spell) => spells.Exists(spell) && !spells.TriggeredSpells(spell).Any() && !spells.GetSpellsOfScriptEffects(spell).Any()
        && !spells.HasEffect(spell, e => e is not (SpellEffectType.None or SpellEffectType.Dummy or SpellEffectType.ScriptEffect or SpellEffectType.ApplyAura))
        && !spells.HasAura(spell, a => a is not (SpellAuraType.None or SpellAuraType.Dummy or SpellAuraType.PeriodicDummy));

    /// <summary>None of its effects can cast another spell, and none leaves it to a script of the server.</summary>
    public static bool CastsNothing(this IDbcSpellService spells, uint spell) => spells.Exists(spell) && !spells.TriggeredSpells(spell).Any()
        && !spells.HasEffect(spell, e => e is SpellEffectType.Dummy or SpellEffectType.ScriptEffect or SpellEffectType.ApplyAura);

    /// <summary>Whoever has it can't cast.</summary>
    public static bool IsStun(this IDbcSpellService spells, uint spell) => spells.HasAura(spell, a => a is SpellAuraType.ModStun or SpellAuraType.ModStunDisableGravity);

    /// <summary>Whoever has it can't act or go away: a step of a scene, for a short time.</summary>
    public static bool HoldsFast(this IDbcSpellService spells, uint spell) => spells.HasAura(spell, a => a is SpellAuraType.ModStun or SpellAuraType.ModRoot or SpellAuraType.ModRoot2 or SpellAuraType.ModConfuse
        or SpellAuraType.ModStunDisableGravity or SpellAuraType.ModRootDisableGravity);

    /// <summary>It ends on its own when the caster attacks or is seen.</summary>
    public static bool IsStealth(this IDbcSpellService spells, uint spell) => spells.HasAura(spell, a => a == SpellAuraType.ModStealth);

    /// <summary>The creatures which appear with the spell, or with one which it casts.</summary>
    public static IEnumerable<uint> SummonedBy(this IDbcSpellService spells, uint spell)
    {
        foreach (var cast in spells.TriggeredSpells(spell).Prepend(spell))
            for (int i = 0, count = spells.Exists(cast) ? spells.GetSpellEffectsCount(cast) : 0; i < count; ++i)
                if (spells.GetSpellEffectType(cast, i) == SpellEffectType.Summon && spells.GetSpellEffectMiscValueA(cast, i) is > 0 and var creature)
                    yield return creature;
    }

    /// <summary>The game objects which appear with the spell, or with one which it casts.</summary>
    public static IEnumerable<uint> ObjectsOf(this IDbcSpellService spells, uint spell)
    {
        foreach (var cast in spells.TriggeredSpells(spell).Prepend(spell))
            for (int i = 0, count = spells.Exists(cast) ? spells.GetSpellEffectsCount(cast) : 0; i < count; ++i)
                if (spells.GetSpellEffectType(cast, i) is SpellEffectType.TransDoor or SpellEffectType.SummonObjectWild or SpellEffectType.SummonObjectSlot1
                        or SpellEffectType.SummonObjectSlot2 or SpellEffectType.SummonObjectSlot3 or SpellEffectType.SummonObjectSlot4
                    && spells.GetSpellEffectMiscValueA(cast, i) is > 0 and var gameObject)
                    yield return gameObject;
    }

    /// <summary>The event which the spell sends, null = none.</summary>
    public static uint? EventOf(this IDbcSpellService spells, uint spell)
    {
        for (int i = 0, count = spells.Exists(spell) ? spells.GetSpellEffectsCount(spell) : 0; i < count; ++i)
            if (spells.GetSpellEffectType(spell, i) == SpellEffectType.SendEvent && spells.GetSpellEffectMiscValueA(spell, i) is > 0 and var sent)
                return sent;
        return null;
    }

    /// <summary>The first spell surely casts the one which always comes with it: its data tells it, or they are parts of one ability. Spells which no client has are such parts, too.</summary>
    public static bool IsPartOf(this IDbcSpellService spells, uint spell, uint first) => spells.TriggeredSpells(first).Contains(spell) ||
        spells.SpellCount > 0 && (!spells.Exists(spell) || spells.GetName(first) is { Length: > 0 } name && spells.GetName(spell)?.StartsWith(name, StringComparison.Ordinal) == true);

    /// <summary>At least one of its effects is on the caster.</summary>
    public static bool HasCasterAsTarget(this IDbcSpellService spells, uint spell) => spells.HasTarget(spell, t => t == SpellTarget.UnitCaster);

    private static bool HasTarget(this IDbcSpellService spells, uint spell, Func<SpellTarget, bool> isIt)
    {
        for (int i = 0, count = spells.GetSpellEffectsCount(spell); i < count; ++i)
            if (spells.GetSpellEffectTargetType(spell, i) is var (a, b) && (isIt(a) || isIt(b)))
                return true;
        return false;
    }

    private static bool HasEffect(this IDbcSpellService spells, uint spell, Func<SpellEffectType, bool> isIt)
    {
        for (int i = 0, count = spells.GetSpellEffectsCount(spell); i < count; ++i)
            if (isIt(spells.GetSpellEffectType(spell, i)))
                return true;
        return false;
    }

    public static bool IsHeal(this IDbcSpellService spells, uint spell) => spells.Exists(spell) &&
        spells.HasEffect(spell, e => e is SpellEffectType.Heal or SpellEffectType.HealMaxHealth or SpellEffectType.HealPct or SpellEffectType.HealMechanical) &&
        !spells.HasTarget(spell, IsOneEnemy);

    /// <summary>It does nothing else than that, so it takes no aura away.</summary>
    public static bool OnlyHeals(this IDbcSpellService spells, uint spell) => spells.IsHeal(spell) && !spells.TriggeredSpells(spell).Any() &&
        !spells.HasEffect(spell, e => e is not (SpellEffectType.None or SpellEffectType.Heal or SpellEffectType.HealMaxHealth or SpellEffectType.HealPct or SpellEffectType.HealMechanical or SpellEffectType.Dummy));

    /// <summary>The target flies away.</summary>
    public static bool ThrowsTarget(this IDbcSpellService spells, uint spell) => spells.Exists(spell) && spells.HasEffect(spell, e => e is SpellEffectType.KnockBack or SpellEffectType.KnockBackDest);

    public static bool TeleportsSomebody(this IDbcSpellService spells, uint spell) => spells.Exists(spell) && spells.HasEffect(spell, e => e.IsTeleport());

    /// <summary>The caster goes to a place of the database: in a fight that is a phase of a boss, or the step of a scene.</summary>
    public static bool IsTravel(this IDbcSpellService spells, uint spell) => spells.Exists(spell) &&
        spells.HasEffect(spell, e => e.IsTeleport()) && spells.HasTarget(spell, t => t == SpellTarget.UnitCaster) && spells.HasTarget(spell, t => t == SpellTarget.DestDb);

    /// <summary>The caster jumps or runs to where the spell goes.</summary>
    public static bool MovesCaster(this IDbcSpellService spells, uint spell) => spells.Exists(spell) &&
        spells.HasEffect(spell, e => e is SpellEffectType.Leap or SpellEffectType.LeapBack or SpellEffectType.Jump or SpellEffectType.JumpDest or SpellEffectType.Charge or SpellEffectType.ChargeDest);

    /// <summary>Its aura stays until something removes it.</summary>
    public static bool IsEndlessAura(this IDbcSpellService spells, uint spell) => spells.Exists(spell) &&
        spells.GetSpellDuration(spell) == TimeSpan.MaxValue && spells.HasEffect(spell, e => e == SpellEffectType.ApplyAura);

    /// <summary>It gives an aura which stays, a passive one has no duration at all.</summary>
    public static bool HasAuraWithoutEnd(this IDbcSpellService spells, uint spell) => spells.Exists(spell) && !spells.HasEnd(spell) && spells.HasEffect(spell, e => e == SpellEffectType.ApplyAura);

    /// <summary>It does nothing else than that: cast again while the aura is there, nothing changes.</summary>
    public static bool IsOnlyEndlessAura(this IDbcSpellService spells, uint spell) => spells.IsEndlessAura(spell) && !spells.IsChannel(spell) &&
        !spells.HasEffect(spell, e => e is not (SpellEffectType.None or SpellEffectType.ApplyAura));

    /// <summary>The caster channels it until something stops it, e.g. a beam.</summary>
    public static bool IsEndlessChannel(this IDbcSpellService spells, uint spell) => spells.IsChannel(spell) && spells.GetSpellDuration(spell) == TimeSpan.MaxValue;

    public static bool IsChannel(this IDbcSpellService spells, uint spell) => spells.Exists(spell) && (spells.GetAttributes<SpellAttr1>(spell) & (SpellAttr1.IsChannelled | SpellAttr1.IsSelfChannelled)) != 0;

    /// <summary>In milliseconds, null = it is no aura, or one which is over soon, or never.</summary>
    public static int? BuffDurationOf(this IDbcSpellService spells, uint spell) => spells.SpellCount > 0 && spells.Exists(spell) && spells.HasEffect(spell, e => e == SpellEffectType.ApplyAura) &&
        spells.GetSpellDuration(spell) is { TotalMinutes: >= 1 and <= 120 } duration ? (int)duration.TotalMilliseconds : null;

    /// <summary>A buff for the friends around the caster, and for the caster itself.</summary>
    public static bool IsBuffAround(this IDbcSpellService spells, uint spell) => spells.BuffDurationOf(spell) != null &&
        spells.HasTarget(spell, t => t is SpellTarget.UnitSrcAreaAlly or SpellTarget.UnitSrcAreaParty or SpellTarget.UnitCasterAreaParty or SpellTarget.UnitCasterAreaRaid);

    /// <summary>Its aura goes away on its own.</summary>
    public static bool HasEnd(this IDbcSpellService spells, uint spell) => spells.GetSpellDuration(spell) is { } duration && duration > TimeSpan.Zero && duration < TimeSpan.MaxValue;

    /// <summary>The caster kills itself.</summary>
    public static bool IsSuicide(this IDbcSpellService spells, uint spell) => spells.Exists(spell) &&
        spells.HasEffect(spell, e => e == SpellEffectType.InstaKill) && spells.HasTarget(spell, t => t == SpellTarget.UnitCaster);

    /// <summary>In milliseconds, 0 = it is instant, or not known.</summary>
    public static int CastTimeOf(this IDbcSpellService? spells, uint spell) => (int)(spells?.GetSpellCastingTime(spell)?.TotalMilliseconds ?? 0);

    /// <summary>The dead can cast it, or nothing is known about it.</summary>
    public static bool IsForTheDead(this IDbcSpellService spells, uint spell) => !spells.Exists(spell) || spells.SpellCount == 0
        || spells.GetAttributes<SpellAttr0>(spell).HasFlag(SpellAttr0.AllowCastWhileDead);

    /// <summary>The credit for the creature, for a quest.</summary>
    public static bool GivesCredit(this IDbcSpellService spells, uint spell, uint creature)
    {
        if (!spells.Exists(spell))
            return false;
        for (int i = 0, count = spells.GetSpellEffectsCount(spell); i < count; ++i)
            if (spells.GetSpellEffectType(spell, i) is SpellEffectType.KillCredit or SpellEffectType.KillCredit2 && spells.GetSpellEffectMiscValueA(spell, i) == creature)
                return true;
        return false;
    }

    /// <summary>It does nothing else: the cores give credits only to players, whatever else is around.</summary>
    public static bool IsOnlyCredit(this IDbcSpellService spells, uint spell) => spells.HasEffect(spell, e => e is SpellEffectType.KillCredit or SpellEffectType.KillCredit2) &&
        !spells.HasEffect(spell, e => e is not (SpellEffectType.None or SpellEffectType.KillCredit or SpellEffectType.KillCredit2));

    /// <summary>The spell gives the credit, or one which it casts.</summary>
    public static bool LeadsToCredit(this IDbcSpellService spells, uint spell, uint creature) =>
        spells.TriggeredSpells(spell).Prepend(spell).Concat(spells.GetSpellsOfScriptEffects(spell)).Any(cast => spells.GivesCredit(cast, creature));

    /// <summary>Part of a quest or of a scene, not of a fight: a credit, the animation of the spawn, a signal to another creature or its death, the way into a vehicle.</summary>
    public static bool IsNoCombatSpell(this IDbcSpellService spells, uint spell) => spells.IsNoTimerSpell(spell)
        || spells.Exists(spell) && !spells.HasEffect(spell, e => e is not (SpellEffectType.None or SpellEffectType.Dummy or SpellEffectType.InstaKill))
        && spells.HasTarget(spell, t => t == SpellTarget.UnitNearbyEntry) || spells.IsHiddenMark(spell) || spells.ChangesOwnFaction(spell);

    /// <summary>It does nothing but to mark the caster for a script, and the player sees neither its aura nor a line in the combat log.</summary>
    private static bool IsHiddenMark(this IDbcSpellService spells, uint spell) => spells.Exists(spell) && spells.IsOnCaster(spell) &&
        !spells.HasEffect(spell, e => e is not (SpellEffectType.None or SpellEffectType.Dummy or SpellEffectType.ApplyAura or SpellEffectType.ScriptEffect)) &&
        !spells.GetSpellsOfScriptEffects(spell).Any() &&
        !spells.HasAura(spell, a => a is not (SpellAuraType.None or SpellAuraType.Dummy)) &&
        spells.GetAttributes<SpellAttr0>(spell) is var attributes && (attributes.HasFlag(SpellAttr0.DoNotDisplaySpellBookAuraIconCombatLog) ||
            attributes.HasFlag(SpellAttr0.DoNotLog) && !spells.HasEffect(spell, e => e is not (SpellEffectType.None or SpellEffectType.ScriptEffect)));

    /// <summary>All of its effects are for the caster.</summary>
    public static bool IsOnCaster(this IDbcSpellService spells, uint spell) => !spells.HasTarget(spell, t => t is not (SpellTarget.UnitCaster or SpellTarget.NoTarget));

    /// <summary>It makes the caster an enemy of others for a while, e.g. to spar with them: the fight begins with it.</summary>
    private static bool ChangesOwnFaction(this IDbcSpellService spells, uint spell) =>
        spells.HasAura(spell, a => a == SpellAuraType.ModFaction) && spells.IsOnCaster(spell);

    /// <summary>Credits, spawns and the way into a vehicle: something happens then, a creature does not do it again and again.</summary>
    public static bool IsNoTimerSpell(this IDbcSpellService spells, uint spell) => spells.Exists(spell) &&
        (spells.HasEffect(spell, e => e is SpellEffectType.KillCredit or SpellEffectType.KillCredit2 or SpellEffectType.QuestComplete or SpellEffectType.Spawn) || spells.IsBoarding(spell));

    /// <summary>The target goes where the caster wants.</summary>
    public static bool IsCharm(this IDbcSpellService spells, uint spell) => spells.HasAura(spell, a => a is SpellAuraType.ModCharm or SpellAuraType.ModPossess or SpellAuraType.AoeCharm);

    /// <summary>The target runs around on its own.</summary>
    public static bool IsFear(this IDbcSpellService spells, uint spell) => spells.HasAura(spell, a => a is SpellAuraType.ModFear or SpellAuraType.ModFear2 or SpellAuraType.ModConfuse);

    /// <summary>It lies there until something ends it.</summary>
    public static bool IsEndlessFeignDeath(this IDbcSpellService spells, uint spell) => spells.CanBeFeignDeath(spell) && spells.IsEndlessAura(spell);

    /// <summary>Who has it looks like dead. The spells for creatures often have no aura of that, but one of a script, and it can't move.</summary>
    public static bool CanBeFeignDeath(this IDbcSpellService spells, uint spell) => spells.HasAura(spell, a => a == SpellAuraType.FeignDeath) ||
        spells.HasAura(spell, a => a == SpellAuraType.Dummy) && spells.HasAura(spell, a => a == SpellAuraType.ModStun);

    /// <summary>The caster gets into a vehicle.</summary>
    public static bool IsBoarding(this IDbcSpellService spells, uint spell) => spells.HasAura(spell, a => a == SpellAuraType.ControlVehicle);

    /// <summary>The target sees other things as long as it has the aura. What ends by itself is of a cast, and a ride ends when the player gets off.</summary>
    public static bool IsPhasing(this IDbcSpellService spells, uint spell) => !spells.HasEnd(spell) && !spells.IsBoarding(spell) && spells.HasAura(spell, a =>
        a is SpellAuraType.Phase or SpellAuraType.PhaseGroup or SpellAuraType.PhaseAlwaysVisible or SpellAuraType.ModInvisibilityDetect or SpellAuraType.ModInvisibility);

    /// <summary>A creature is with the target as long as it has the aura, e.g. a helper in the area of a quest. The pets of the classes aren't meant.</summary>
    public static bool BringsCompanion(this IDbcSpellService spells, uint spell) => spells.HasEffect(spell, e => e == SpellEffectType.Summon) && spells.HasEffect(spell, e => e == SpellEffectType.ApplyAura) &&
        !spells.HasEnd(spell) && !spells.IsBoarding(spell) && !spells.GetSpellFamily(spell).IsOfClass();

    /// <summary>One of its effects gives such an aura.</summary>
    public static bool HasAura(this IDbcSpellService spells, uint spell, Func<SpellAuraType, bool> isMeant)
    {
        for (int i = 0, count = spells.Exists(spell) ? spells.GetSpellEffectsCount(spell) : 0; i < count; ++i)
            if (isMeant(spells.GetSpellAuraType(spell, i)))
                return true;
        return false;
    }

    /// <summary>The phases which auras of the players give, with the spell.</summary>
    public static Dictionary<uint, uint> PhasesOfPlayerAuras(this IDbcSpellService spells, IReadOnlyList<SniffEventCollector> sniffs)
    {
        var phases = new Dictionary<uint, uint>();
        foreach (var sniff in sniffs)
        {
            if (sniff.PlayerGuid is not { } guid)
                continue;
            var player = guid.ToHexString();
            foreach (var spell in sniff.Events.Where(e => e.Type == SniffEventType.AuraApplied && e.Guid == player && e.Spell != null).Select(e => e.Spell!.Value).Distinct())
                for (int i = 0, count = spells.Exists(spell) ? spells.GetSpellEffectsCount(spell) : 0; i < count; ++i)
                    if (spells.GetSpellAuraType(spell, i) == SpellAuraType.Phase && spells.GetSpellEffectMiscValueB(spell, i) is > 0 and var phase)
                        phases.TryAdd(phase, spell);
        }
        return phases;
    }

    /// <summary>Damage to one enemy from a distance: with a cast bar, or with a bow.</summary>
    public static bool IsShot(this IDbcSpellService spells, uint spell) => spells.Exists(spell) && spells.HasTarget(spell, IsOneEnemy) &&
        spells.HasEffect(spell, e => e is SpellEffectType.SchoolDamage or SpellEffectType.WeaponDamage or SpellEffectType.WeaponPercentDamage or SpellEffectType.WeaponDamageNoschool) &&
        (spells.GetSpellCastingTime(spell) > TimeSpan.Zero || spells.IsRangedAttack(spell));

    /// <summary>With a bow or a gun.</summary>
    public static bool IsRangedAttack(this IDbcSpellService spells, uint spell) => spells.Exists(spell) && spells.GetAttributes<SpellAttr0>(spell).HasFlag(SpellAttr0.UsesRangedSlot);

    /// <summary>A heal of anybody is for them, too: nobody heals the enemy.</summary>
    public static bool IsForFriends(this IDbcSpellService spells, uint spell) => spells.Exists(spell) &&
        spells.HasTarget(spell, t => t is SpellTarget.UnitTargetAny && spells.IsHeal(spell) || t is SpellTarget.UnitTargetAlly or SpellTarget.UnitTargetParty
            or SpellTarget.UnitTargetRaid or SpellTarget.UnitTargetChainhealAlly) &&
        !spells.HasTarget(spell, IsOneEnemy);

    /// <summary>The caster has to choose the target, the spell does not find one.</summary>
    public static bool NeedsTarget(this IDbcSpellService spells, uint spell) => spells.Exists(spell) && spells.HasTarget(spell, t => IsOneEnemy(t) ||
        t is SpellTarget.UnitTargetAny or SpellTarget.UnitTargetAlly or SpellTarget.UnitTargetParty or SpellTarget.UnitTargetRaid or SpellTarget.UnitTargetChainhealAlly or SpellTarget.DestTargetAny);

    /// <summary>The caster has to choose the place, the spell does not find one.</summary>
    public static bool NeedsPlace(this IDbcSpellService spells, uint spell) => spells.AllPlaces(spell, IsChosenPlace);

    /// <summary>It can't be cast on anybody but an enemy.</summary>
    public static bool NeedsEnemy(this IDbcSpellService spells, uint spell) => spells.Exists(spell) && (spells.HasTarget(spell, IsOneEnemy) || spells.JumpsToTarget(spell));

    /// <summary>The caster appears next to its target, e.g. behind it: cast on itself it goes nowhere.</summary>
    private static bool JumpsToTarget(this IDbcSpellService spells, uint spell) =>
        spells.HasEffect(spell, e => e.IsTeleport()) && spells.HasTarget(spell, t => t is >= SpellTarget.DestTargetFront and <= SpellTarget.DestTargetFrontLeft);

    /// <summary>It goes to where the channel of the caster is: without one the server casts nothing.</summary>
    public static bool NeedsChannel(this IDbcSpellService spells, uint spell) =>
        spells.AllPlaces(spell, t => t is SpellTarget.DestChannelTarget or SpellTarget.UnitChannelTarget or SpellTarget.DestChannelCaster);

    /// <summary>The spell has no target to choose: the creature itself, or everything around it.</summary>
    public static bool IsAroundCaster(this IDbcSpellService spells, uint spell) => spells.AllPlaces(spell, IsCasterOrAround) && !spells.JumpsToTarget(spell);

    /// <summary>Where each effect of the spell goes, false = it goes nowhere.</summary>
    private static bool AllPlaces(this IDbcSpellService spells, uint spell, Func<SpellTarget, bool> isIt)
    {
        if (!spells.Exists(spell))
            return false;
        bool any = false;
        for (int i = 0, count = spells.GetSpellEffectsCount(spell); i < count; ++i)
        {
            var (a, b) = spells.GetSpellEffectTargetType(spell, i);
            // (the first one is where, the second one who is hit there)
            var where = a == SpellTarget.NoTarget ? b : a;
            if (where == SpellTarget.NoTarget)
                continue;
            if (!isIt(where))
                return false;
            any = true;
        }
        return any;
    }

    /// <summary>The database has to say which entry.</summary>
    internal static bool IsOfEntry(this SpellTarget target) => target.IsNearbyEntry() || target is SpellTarget.UnitSrcAreaEntry or SpellTarget.UnitDestAreaEntry
        or SpellTarget.UnitConeEntry or SpellTarget.UnitConeEntry110;

    /// <summary>Conditions of the database (on CMaNGOS spell_script_target) choose whom it hits.</summary>
    public static bool NeedsConditions(this IDbcSpellService spells, uint spell) => spells.Exists(spell) && spells.HasTarget(spell, IsOfEntry);

    private static bool IsOneEnemy(SpellTarget target) => target is SpellTarget.UnitTargetEnemy or SpellTarget.DestTargetEnemy;

    private static bool IsChosenPlace(SpellTarget target) => target is SpellTarget.UnitDestAreaEntry or SpellTarget.UnitDestAreaEnemy or SpellTarget.UnitDestAreaAlly
        or SpellTarget.UnitDestAreaParty or SpellTarget.DestDest or SpellTarget.DestDestRandom or SpellTarget.DestDestRadius;

    private static bool IsCasterOrAround(SpellTarget target) => target is SpellTarget.UnitCaster or SpellTarget.SrcCaster or SpellTarget.DestCaster
        or SpellTarget.UnitSrcAreaEnemy or SpellTarget.UnitSrcAreaAlly or SpellTarget.UnitSrcAreaParty or SpellTarget.UnitSrcAreaEntry
        or SpellTarget.UnitCasterAreaParty or SpellTarget.UnitCasterAreaRaid or SpellTarget.DestCasterSummon || IsOwn(target) || target.IsNearbyEntry() || IsCone(target) || IsPlaceNextToCaster(target);

    /// <summary>Whoever summoned the caster, or its pet: they are found, no matter how far away.</summary>
    private static bool IsOwn(SpellTarget target) => target is SpellTarget.UnitMaster or SpellTarget.UnitSummoner or SpellTarget.UnitPet;

    /// <summary>In front of the caster, wherever it looks.</summary>
    private static bool IsCone(SpellTarget target) => target is SpellTarget.UnitConeEnemy24 or SpellTarget.UnitConeEnemy54 or SpellTarget.UnitConeEnemy104
        or SpellTarget.UnitConeAlly or SpellTarget.UnitConeEntry or SpellTarget.UnitConeEntry110;

    private static bool IsPlaceNextToCaster(SpellTarget target) => target is >= SpellTarget.DestCasterFrontRight and <= SpellTarget.DestCasterFrontLeft
        or >= SpellTarget.DestCasterFront and <= SpellTarget.DestCasterLeft or SpellTarget.DestCasterRandom or SpellTarget.DestCasterRadius;
}
