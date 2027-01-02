using System.Collections.Generic;
using System.Linq;
using WDE.Common.Managers;
using WDE.EventAiEditor.Data;
using WDE.EventAiEditor.Models;

namespace WDE.EventAiEditor.Inspections;

/// <summary>A target which is nobody at that event: the server does nothing then.</summary>
public class ActionTargetInspection : IActionInspection
{
    private const string TargetType = "EventAiTargetParameter";

    private enum Target : long
    {
        Self = 0,
        Hostile = 1,
        HostileSecondAggro = 2,
        HostileLastAggro = 3,
        HostileRandom = 4,
        HostileRandomNotTop = 5,
        ActionInvoker = 6,
        ActionInvokerOwner = 7,
        HostileRandomPlayer = 8,
        HostileRandomNotTopPlayer = 9,
        EventSender = 10
    }

    private const uint TimerInCombat = 0, TimerOutOfCombat = 1, Health = 2, Mana = 3, Evade = 7, SpellHit = 8, Range = 9, OutOfCombatSight = 10, Spawned = 11, TargetHealth = 12, TargetCasting = 13, TargetMana = 18,
        ReachedHome = 21, Aura = 23, TargetAura = 24, MissingAura = 27, TargetMissingAura = 28, TimerGeneric = 29, ReceiveAiEvent = 30, Energy = 31, SpellHitTarget = 34;

    private const uint QuestEvent = 15, CastEvent = 16, KilledMonster = 33;

    private static readonly HashSet<uint> WithoutInvoker =
        [TimerInCombat, TimerOutOfCombat, Health, Mana, Evade, Range, Spawned, TargetHealth, TargetCasting, TargetMana, ReachedHome, Aura, TargetAura, MissingAura, TargetMissingAura, TimerGeneric, Energy];

    private readonly Dictionary<uint, int> targetOfAction = new();

    public ActionTargetInspection(IEventAiDataManager dataManager)
    {
        foreach (var action in dataManager.GetAllData(EventOrAction.Action))
            if (action.Parameters?.ToList().FindIndex(p => p.Type == TargetType) is >= 0 and var index)
                targetOfAction[action.Id] = index;
    }

    public InspectionResult? Inspect(EventAiAction a)
    {
        if (a.Parent is not { } e || !targetOfAction.TryGetValue(a.Id, out var index) || ProblemOf(e.Id, a.Id, a.GetParameter(index).Value) is not { } problem)
            return null;
        return new InspectionResult { Severity = DiagnosticSeverity.Error, Message = problem, Line = a.LineId };
    }

    /// <param name="eventId">when the action is done</param>
    /// <param name="actionId">which has the target</param>
    /// <param name="target">of the action</param>
    /// <returns>null = it can be somebody</returns>
    public static string? ProblemOf(uint eventId, uint actionId, long target) => (Target)target switch
    {
        Target.Self when actionId is QuestEvent or CastEvent or KilledMonster => "The target has to be a player, and the creature itself is none: nobody gets the credit",
        Target.ActionInvoker or Target.ActionInvokerOwner when WithoutInvoker.Contains(eventId) => "This event has no invoker, so the target is nobody and the action does nothing",
        Target.EventSender when eventId is not (ReceiveAiEvent or SpellHit or SpellHitTarget) => "This event has no sender, so the target is nobody and the action does nothing",
        >= Target.Hostile and <= Target.HostileRandomNotTop or Target.HostileRandomPlayer or Target.HostileRandomNotTopPlayer when eventId is TimerOutOfCombat or OutOfCombatSight or ReachedHome =>
            "This event comes only out of combat, when there is no enemy, so the target is nobody and the action does nothing",
        _ => null
    };
}
