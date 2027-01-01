using System.Collections.Generic;
using System.Linq;
using WDE.Common.Managers;
using WDE.MVVM.Observable;
using WDE.SmartScriptEditor.Data;
using WDE.SmartScriptEditor.Models;

namespace WDE.SmartScriptEditor.Inspections;

/// <summary>The core skips such a row when it loads the scripts.</summary>
public class RemovedFromCoreInspection : IEventInspection, IActionInspection
{
    private HashSet<int> events = [];
    private HashSet<int> actions = [];

    public RemovedFromCoreInspection(ISmartDataManager smartDataManager)
    {
        smartDataManager.GetAllData(SmartType.SmartEvent).SubscribeAction(list => events = RemovedOf(list));
        smartDataManager.GetAllData(SmartType.SmartAction).SubscribeAction(list => actions = RemovedOf(list));
    }

    // (Deprecated alone only means that there is something better)
    private static HashSet<int> RemovedOf(IReadOnlyList<SmartGenericJsonData> list) => [.. list.Where(d => d is { Deprecated: true, DeprecatedIn.Count: > 0 }).Select(d => d.Id)];

    public InspectionResult? Inspect(SmartEvent e) => events.Contains(e.Id) ? Removed(e, "event") : null;

    public InspectionResult? Inspect(SmartAction a) => actions.Contains(a.Id) ? Removed(a, "action") : null;

    private static InspectionResult Removed(SmartBaseElement element, string what) => new()
    {
        Severity = DiagnosticSeverity.Error,
        Message = $"The core doesn't have this {what} ({element.Id}) any more and skips it, use another one",
        Line = element.VirtualLineId
    };
}
