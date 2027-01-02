using WDE.Common.Managers;
using WDE.EventAiEditor.Models;

namespace WDE.EventAiEditor.Inspections;

/// <summary>Events which the server repeats only with times.</summary>
public class RepeatWithoutTimerInspection : IEventInspection
{
    private const uint Health = 2, Mana = 3, TargetHealth = 12, TargetMana = 18, Energy = 31, SelectAttackingTarget = 32, FacingTarget = 33;
    private const int MinTime = 2, MaxTime = 3;

    public InspectionResult? Inspect(EventAiEvent e)
    {
        if (e.Id is not (Health or Mana or TargetHealth or TargetMana or Energy or SelectAttackingTarget or FacingTarget) || ((EventAiFlag)e.Flags.Value & EventAiFlag.Repeatable) == 0 ||
            e.ParametersCount <= MaxTime || e.GetParameter(MinTime).Value != 0 || e.GetParameter(MaxTime).Value != 0)
            return null;
        return new InspectionResult
        {
            Severity = DiagnosticSeverity.Warning, Line = e.LineId,
            Message = $"The event is repeatable, but `{e.GetParameter(MinTime).Name}` and `{e.GetParameter(MaxTime).Name}` are 0: the server removes the flag and the event comes only once"
        };
    }
}
