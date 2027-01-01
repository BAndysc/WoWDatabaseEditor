using WDE.Common.Managers;
using WDE.SmartScriptEditor.Models;

namespace WDE.SmartScriptEditor.Inspections;

/// <summary>A player who steers a vehicle charms it, and that happens before the event.</summary>
public class RiddenCreatureInspection : IEventInspection
{
    public InspectionResult? Inspect(SmartEvent e)
    {
        if (e.Id != SmartConstants.EventPassengerBoarded || (e.Flags.Value & SmartConstants.EventFlagWhileCharmed) != 0)
            return null;

        return new InspectionResult
        {
            Severity = DiagnosticSeverity.Info,
            Line = e.VirtualLineId,
            Message = $"A passenger who steers the creature charms it: then this does not happen without the flag \"while charmed\" ({SmartConstants.EventFlagWhileCharmed}), which the rows of its lists need, too"
        };
    }
}
