using WDE.Common.Database;
using WDE.Common.Managers;
using WDE.SmartScriptEditor.Models;

namespace WDE.SmartScriptEditor.Inspections;

/// <summary>For cores where the script of an area trigger has nothing to look around from, not even the player.</summary>
public class AreaTriggerTargetsInspection : IActionInspection
{
    public InspectionResult? Inspect(SmartAction a)
    {
        if (a.Parent?.Parent is not { SourceType: SmartScriptType.AreaTrigger })
            return null;

        if (Crashes(a.Source.Id) || Crashes(a.Target.Id))
            return Of(a, "The core looks around the object of the script, and an area trigger has none: this target crashes the server. Use the guid of the creature or object");

        if (FindsNothing(a.Source.Id) || FindsNothing(a.Target.Id))
            return Of(a, "The core looks around the object of the script, and an area trigger has none: this target finds nobody. Use the guid of the creature or object, or the invoker");

        return null;
    }

    private static InspectionResult Of(SmartAction a, string message) => new() { Severity = DiagnosticSeverity.Error, Line = a.VirtualLineId, Message = message };

    private static bool Crashes(int target) => target is SmartConstants.TargetClosestCreature or SmartConstants.TargetClosestGameObject;

    private static bool FindsNothing(int target) => target is SmartConstants.TargetCreatureRange or SmartConstants.TargetCreatureDistance
        or SmartConstants.TargetGameObjectRange or SmartConstants.TargetGameObjectDistance
        or SmartConstants.TargetPlayerRange or SmartConstants.TargetPlayerDistance or SmartConstants.TargetClosestPlayer;
}
