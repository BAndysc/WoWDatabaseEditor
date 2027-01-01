using System.Linq;
using WDE.SmartScriptEditor.Models;

namespace WDE.TrinitySmartScriptEditor.Exporter;

/// <summary>
/// "After previous movement" is saved as an event (the path ended, the point was reached) which calls a list.
/// Such an event can be shown as a part of the event which starts the movement only when saving gives the same event back.
/// </summary>
public static class AfterMovementRows
{
    /// <param name="start">the event whose last action starts the movement</param>
    /// <param name="arrival">the event at the end of the movement, its first action begins an inline list</param>
    public static bool CanBeMerged(SmartEvent start, SmartEvent arrival) =>
        // a patrol: the end of a path starts it again
        start != arrival &&
        // another arrival could have been merged there already
        start.Actions.Count > 0 && start.Actions[^1].Id is SmartConstants.ActionStartWaypointsPath or SmartConstants.ActionMovePoint &&
        start.Actions.Any(a => a.Id is SmartConstants.ActionBeginInlineActionList or SmartConstants.ActionAfter) &&
        HasDefaultTimer(arrival.Actions[0]) &&
        arrival.Chance.Value == start.Chance.Value && arrival.Chance.Value >= 100 &&
        arrival.Phases.Value == 0 && arrival.Conditions.Count == 0 &&
        arrival.Flags.Value == (start.Flags.Value & SmartConstants.EventFlagWhileCharmed);

    private static bool HasDefaultTimer(SmartAction beginList) =>
        beginList.GetParameter(0).Value == 0 && beginList.GetParameter(1).Value == 0;
}
