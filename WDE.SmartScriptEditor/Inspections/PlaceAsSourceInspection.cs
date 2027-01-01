using WDE.Common.Managers;
using WDE.SmartScriptEditor.Data;
using WDE.SmartScriptEditor.Models;

namespace WDE.SmartScriptEditor.Inspections;

/// <summary>The cores have one target for who does it: a row with a place there is done by nobody.</summary>
public class PlaceAsSourceInspection(ISmartDataManager data) : IActionInspection
{
    public InspectionResult? Inspect(SmartAction a)
    {
        if (a.Source.Id != SmartConstants.SourceNone || !data.IsPlace(a.Target.Id) ||
            !data.Contains(SmartType.SmartAction, a.Id) || !data.GetRawData(SmartType.SmartAction, a.Id).TargetIsSource)
            return null;

        return new InspectionResult
        {
            Severity = DiagnosticSeverity.Error,
            Line = a.VirtualLineId,
            Message = $"Nobody does it: a place is no creature. The target of the row has to be who does it (e.g. {SmartConstants.TargetSelf}, self)"
        };
    }
}
