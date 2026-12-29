using System.Collections.Generic;
using System.Linq;
using WDE.PacketViewer.Extraction.Combat;
using WDE.PacketViewer.Extraction.Drafts;

namespace WDE.PacketViewer.Extraction.Verification;

/// <summary>Something wrong with a spell of the script.</summary>
internal readonly record struct CastProblem(ScriptFaults Fault, string Text);

/// <summary>Compares on whom a script casts a spell with the targets in the sniffs.</summary>
internal sealed class CastTargets(CreatureComparison comparison)
{
    private const int ShownTargets = 3;
    /// <summary>Once can be an aura which somebody removed.</summary>
    private const int EnoughOverAura = 2;

    private readonly CombatRecord fights = comparison.Fights;

    public IEnumerable<CastProblem> Problems(ScriptedCast cast, CombatObservation seen)
    {
        // without the data nothing tells if the spell hits what is around the caster
        if (comparison.Spells.SpellCount == 0)
            yield break;
        if (Wrong(cast, seen) is { } wrong)
            yield return new CastProblem(ScriptFaults.Target, wrong);

        var all = seen.OnSelf + seen.OnOthers;
        var isMostlyOnCreatures = seen.OnCreatures * 2 > all;
        if (cast.OnCreature is > 0 and var named && isMostlyOnCreatures && fights.TargetEntries.TryGetValue(cast.Spell, out var hit) && !hit.Contains(named))
            yield return new CastProblem(ScriptFaults.Target, $"The script casts it on {named}, it was cast on {string.Join(", ", hit.Take(ShownTargets))}");
        if (cast.IsOnPlayers && isMostlyOnCreatures)
            yield return new CastProblem(ScriptFaults.Target, $"The script casts it on players only, it was cast on creatures {seen.OnCreatures} of {all} times");

        if (cast.How is not { } how)
            yield break;
        if (how.IsByTarget)
            yield return new CastProblem(ScriptFaults.CastFlags, "The script lets the target cast it (cast flag), the creature cast it itself");
        if (how.IsTriggered && seen.WithBar > 0)
            yield return new CastProblem(ScriptFaults.CastFlags, $"The script casts it at once (cast flag triggered), {seen.WithBar} casts had a cast time");
        if (how.NeedsNoAura && seen.OverOwnAura >= EnoughOverAura)
            yield return new CastProblem(ScriptFaults.CastFlags,
                $"The script waits until the target does not have the aura any more (cast flag), it was cast {seen.OverOwnAura} times on a target which had it");
        if (how is { OnlyPlayers: true, Target.IsRandom: true } && seen.OnCreatures > 0)
            yield return new CastProblem(ScriptFaults.CastFlags, $"The script casts it on players only (cast flag), it was cast on creatures {seen.OnCreatures} of {all} times");
    }

    /// <returns>null = nothing is wrong with it</returns>
    public static string? Wrong(ScriptedCast cast, CombatObservation seen)
    {
        if (cast.How is { Target: CombatTarget.Nobody })
            return "The cast has no target, or one which the event does not have: the server casts nothing";
        if (cast.How is not { } how || !cast.TargetIsKnown || seen.IsAroundCaster)
            return null;

        int all = seen.OnOthers + seen.OnSelf, onEnemies = seen.OnOtherEnemy + seen.OnVictim;
        if (how.Cast is CombatCast.HurtFriend or CombatCast.FriendWithoutBuff)
            return how.Target switch
            {
                CombatTarget.Friend => null,
                CombatTarget.Self => seen.SurelyOnOthers == 0 ? null
                    : $"The event finds a friend, but the script casts it on itself. It was cast on others {seen.OnOthers} of {all} times: the target has to be the one of the event",
                _ => "The event finds a friend, but the script casts it on its enemy: the target has to be the one of the event"
            };
        if (how.Target == CombatTarget.Friend)
            return seen.IsShot ? "The script casts it on a friend, but it is for enemies" : null;
        if (how.Target == CombatTarget.Self && seen.SurelyOnOthers > seen.OnSelf + seen.WithoutTarget)
            return $"The script casts it on itself, it was cast on others {seen.SurelyOnOthers} of {all} times";
        if (how.Target is CombatTarget.Victim or CombatTarget.RandomEnemy or CombatTarget.RandomEnemyButVictim && (seen.IsHeal || seen.IsForFriends) && seen.OnOthers > 0)
            return "The script casts it on its enemy, but it is for friends";
        if (how.Target == CombatTarget.Victim && seen.IsOnRandomEnemy)
            return $"The script casts it on the one with the most threat, it was cast on another enemy than its victim {seen.OnOtherEnemy} of {onEnemies} times";
        if (how.Target.IsRandom && seen.IsOnlyOnVictim)
            return $"The script casts it on a random enemy, it was cast on its victim {seen.OnVictim} of {onEnemies} times, " +
                   $"though others fought with it in {seen.OnVictimOfSeveral} of them";
        if (how.Target == CombatTarget.RandomEnemyButVictim && !seen.IsOnRandomEnemy && seen.OnVictim >= VerificationLimits.EnoughOccasions)
            return $"The script never casts it on the one with the most threat, it was cast on its victim {seen.OnVictim} of {onEnemies} times";
        return how.Target != CombatTarget.Self && !seen.NeedsEnemy && seen.OnSelf > seen.OnOthers ? $"It was cast on itself {seen.OnSelf} of {all} times" : null;
    }
}
