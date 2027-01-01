using WDE.Common.Managers;
using WDE.SmartScriptEditor.Models;

namespace WDE.SmartScriptEditor.Inspections;

/// <summary>The last parameter of "closest creature" looks like "alive", but it is the opposite.</summary>
public class AttackOfTheDeadInspection : IActionInspection
{
    private const int StateParameter = 2;
    /// <summary>1 in all cores, 3 (also feigning death) only in some</summary>
    private const int Dead = 1, EffectivelyDead = 3;

    public InspectionResult? Inspect(SmartAction a)
    {
        if (a.Id != SmartConstants.ActionAttackStart || a.Target.Id != SmartConstants.TargetClosestCreature ||
            a.Target.GetParameter(StateParameter).Value is not (Dead or EffectivelyDead))
            return null;

        return new InspectionResult
        {
            Severity = DiagnosticSeverity.Error,
            Line = a.VirtualLineId,
            Message = "The target is a dead creature, nobody can attack it. Living creatures are found with 0"
        };
    }
}
