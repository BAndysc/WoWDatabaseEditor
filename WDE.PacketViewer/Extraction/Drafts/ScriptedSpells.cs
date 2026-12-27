using WDE.PacketViewer.Extraction.Drafts.Models;

namespace WDE.PacketViewer.Extraction.Drafts;

/// <summary>Reads how scripts cast spells in fights.</summary>
public static class ScriptedSpells
{
    /// <returns>null = the event is none of a fight, or one which a sniff tells nothing about</returns>
    public static CombatSpell? Read(EventAiEvent e, EventAiAction action)
    {
        var flags = (EventAiCastFlags)action.Params[2];
        var cast = new CombatSpell
        {
            Spell = (uint)action.Params[0], CastFlags = (int)(flags & ~(EventAiCastFlags.MainSpell | EventAiCastFlags.AuraNotPresent | EventAiCastFlags.PlayerOnly)),
            IsMainSpell = flags.HasFlag(EventAiCastFlags.MainSpell), NeedsNoAura = flags.HasFlag(EventAiCastFlags.AuraNotPresent), OnlyPlayers = flags.HasFlag(EventAiCastFlags.PlayerOnly),
            IsTriggered = flags.HasFlag(EventAiCastFlags.Triggered), IsByTarget = flags.HasFlag(EventAiCastFlags.ByTarget),
            Target = (EventAiTarget)action.Params[1] switch
            {
                EventAiTarget.Self or EventAiTarget.None => CombatTarget.Self,
                EventAiTarget.Random => CombatTarget.RandomEnemy,
                EventAiTarget.RandomNotTop => CombatTarget.RandomEnemyButVictim,
                // nobody makes these run
                EventAiTarget.Invoker or EventAiTarget.EventTarget when e.Id is EventAiEventType.TimerInCombat or EventAiEventType.Health => CombatTarget.Nobody,
                EventAiTarget.EventTarget => CombatTarget.Friend,
                _ => CombatTarget.Victim
            }
        };
        if (e.Flags?.HasFlag(EventAiEventFlags.Repeatable) == true)
            cast = cast with { RepeatMin = (int)e.Params[2], RepeatMax = (int)e.Params[3] };
        return e.Id switch
        {
            EventAiEventType.TimerInCombat => cast with { Cast = CombatCast.Timed, FirstMin = (int)e.Params[0], FirstMax = (int)e.Params[1] },
            EventAiEventType.Health => cast with { Cast = CombatCast.LowHealth, HealthPct = (int)e.Params[0], HealthMinPct = (int)e.Params[1] },
            EventAiEventType.Death => cast with { Cast = CombatCast.Death, RepeatMin = 0, RepeatMax = 0 },
            EventAiEventType.Aggro => cast with { Cast = CombatCast.Aggro, RepeatMin = 0, RepeatMax = 0 },
            EventAiEventType.Range => cast with { Cast = CombatCast.Range, RangeMin = (int)e.Params[0], RangeMax = (int)e.Params[1] },
            // the health it lost, in percent or in points
            EventAiEventType.FriendlyHealth => cast with { Cast = CombatCast.HurtFriend, HealthPct = e.Params[4] != 0 ? 100 - (int)e.Params[0] : 0 },
            EventAiEventType.FriendlyMissingBuff => cast with { Cast = CombatCast.FriendWithoutBuff },
            _ => null
        };
    }

    /// <returns>null = the event is none of a fight, or one which a sniff tells nothing about</returns>
    public static CombatSpell? Read(SmartEventType id, SmartEventFlags flags, ScriptParameters e, ScriptParameters action, SmartTargetType target, ISmartScriptDialect dialect)
    {
        var castFlags = (SmartCastFlags)action[1];
        var cast = new CombatSpell
        {
            Spell = (uint)action[0], CastFlags = (int)(castFlags & ~(SmartCastFlags.CombatMove | SmartCastFlags.AuraNotPresent)),
            IsMainSpell = castFlags.HasFlag(SmartCastFlags.CombatMove), NeedsNoAura = castFlags.HasFlag(SmartCastFlags.AuraNotPresent), IsTriggered = castFlags.HasFlag(SmartCastFlags.Triggered),
            Target = target switch
            {
                SmartTargetType.Self => CombatTarget.Self,
                SmartTargetType.Random => CombatTarget.RandomEnemy,
                SmartTargetType.RandomNotTop => CombatTarget.RandomEnemyButVictim,
                SmartTargetType.Invoker when id is SmartEventType.FriendlyHealth or SmartEventType.FriendlyHealthDeficit or SmartEventType.FriendlyMissingBuff => CombatTarget.Friend,
                SmartTargetType.ClosestFriend => CombatTarget.Friend,
                SmartTargetType.None => CombatTarget.Nobody,
                _ => CombatTarget.Victim
            }
        };
        if (!flags.HasFlag(SmartEventFlags.NotRepeatable))
            cast = cast with { RepeatMin = (int)e[2], RepeatMax = (int)e[3] };
        switch (id)
        {
            case SmartEventType.UpdateInCombat:
                return cast with { Cast = CombatCast.Timed, FirstMin = (int)e[0], FirstMax = (int)e[1] };
            case SmartEventType.Health:
                return cast with { Cast = CombatCast.LowHealth, HealthPct = (int)e[1], HealthMinPct = (int)e[0] };
            case SmartEventType.Death:
                return cast with { Cast = CombatCast.Death, RepeatMin = 0, RepeatMax = 0 };
            case SmartEventType.Aggro:
                return cast with { Cast = CombatCast.Aggro, RepeatMin = 0, RepeatMax = 0 };
            case SmartEventType.Range:
                var range = dialect.ReadRange(e);
                cast = cast with { Cast = CombatCast.Range, RangeMin = range.RangeMin, RangeMax = range.RangeMax };
                return flags.HasFlag(SmartEventFlags.NotRepeatable) ? cast : cast with { RepeatMin = range.RepeatMin, RepeatMax = range.RepeatMax };
            case SmartEventType.FriendlyMissingBuff:
                return cast with { Cast = CombatCast.FriendWithoutBuff };
            case SmartEventType.FriendlyHealthDeficit:
                return cast with { Cast = CombatCast.HurtFriend };
            case SmartEventType.FriendlyHealth:
                var friend = dialect.ReadFriendlyHealth(e);
                cast = cast with { Cast = CombatCast.HurtFriend, HealthPct = friend.HealthPct };
                return flags.HasFlag(SmartEventFlags.NotRepeatable) ? cast : cast with { RepeatMin = friend.RepeatMin, RepeatMax = friend.RepeatMax };
            default:
                return null;
        }
    }
}
