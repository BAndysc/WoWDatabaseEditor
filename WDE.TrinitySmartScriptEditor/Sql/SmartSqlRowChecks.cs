using System.Collections.Generic;
using System.Linq;
using WDE.Common.Database;
using WDE.SmartScriptEditor.Data;
using WDE.SmartScriptEditor.Models;

namespace WDE.TrinitySmartScriptEditor.Sql;

/// <summary>What gets lost when rows become a script of the editor.</summary>
public static class SmartSqlRowChecks
{
    /// <param name="lines">of one script</param>
    /// <param name="data">of the core</param>
    public static IEnumerable<string> ProblemsOf(IReadOnlyList<ISmartScriptLine> lines, ISmartDataManager data)
    {
        foreach (var line in lines)
        {
            if (!data.Contains(SmartType.SmartEvent, line.EventType))
                yield return $"Row {line.Id}: this core has no event {line.EventType}, the row is skipped";
            if (!data.Contains(SmartType.SmartAction, line.ActionType))
                yield return $"Row {line.Id}: this core has no action {line.ActionType}, the row is skipped";
            if (!data.Contains(SmartType.SmartTarget, line.TargetType))
                yield return $"Row {line.Id}: this core has no target {line.TargetType}, the row is skipped";
            if (line.ActionType == SmartConstants.ActionNone)
                yield return $"Row {line.Id} has no action, the core skips it. Are the values under the right columns?";
            if (line.Link > 0 && !lines.Any(l => l.Id == line.Link && l.EventType == SmartConstants.EventLink))
                yield return $"Row {line.Id} links to the row {line.Link}, which is {(lines.Any(l => l.Id == line.Link) ? $"not of the event {SmartConstants.EventLink} (link)" : "missing")}: it is not run by the link";
            // (in a list the event does not count, only its times)
            if (line.EventType == SmartConstants.EventLink && line.ScriptSourceType != (int)SmartScriptType.TimedActionList && !lines.Any(l => l.Link == line.Id))
                yield return $"Row {line.Id} waits for a link, but no row links to it: it never runs";
        }
    }
}
