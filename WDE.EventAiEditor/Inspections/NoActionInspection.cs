using WDE.Common.Managers;
using WDE.EventAiEditor.Models;

namespace WDE.EventAiEditor.Inspections
{
    public class NoActionInspection : IEventInspection
    {
        public InspectionResult? Inspect(EventAiEvent e)
        {
            if (e.Actions.Count != 0)
                return null;

            return new InspectionResult()
            {
                Severity = DiagnosticSeverity.Warning,
                Message = "Event has no actions: it is saved, but does nothing.",
                Line = e.LineId
            };
        }
    }
}
