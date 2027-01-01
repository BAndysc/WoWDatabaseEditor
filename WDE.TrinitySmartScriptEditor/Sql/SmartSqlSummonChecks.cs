using System.Collections.Generic;
using System.Linq;
using WDE.Common.Database;
using WDE.SmartScriptEditor.Models;

namespace WDE.TrinitySmartScriptEditor.Sql;

/// <summary>When the parts of a script run which are counted from the moment when the creature appears.</summary>
public static class SmartSqlSummonChecks
{
    /// <param name="Row">id of the row which waits, or starts the list</param>
    /// <param name="MinMs">until its last deed, at least</param>
    /// <param name="MaxMs">until its last deed, at most</param>
    public readonly record struct TimeOfRow(int Row, long MinMs, long MaxMs);

    private const int Update = 60, UpdateOutOfCombat = 1, Respawn = 11, AiInitialized = 37, JustSummoned = 54;

    /// <param name="lines">of the script</param>
    /// <param name="scripts">with the timed lists</param>
    public static IEnumerable<TimeOfRow> TimesOf(IReadOnlyList<ISmartScriptLine> lines, IReadOnlyDictionary<SmartSqlKey, List<ISmartScriptLine>> scripts)
    {
        foreach (var line in lines)
            if (line.EventType is Update or UpdateOutOfCombat && line.EventParam2 > 0)
                yield return new TimeOfRow(line.Id, line.EventParam1, line.EventParam2);
            else if (line.EventType is Respawn or AiInitialized or JustSummoned && line.ActionType == SmartConstants.ActionCallTimedActionList &&
                     scripts.TryGetValue(new SmartSqlKey((int)line.ActionParam1, SmartScriptType.TimedActionList), out var list))
                yield return new TimeOfRow(line.Id, list.Sum(l => l.EventParam1), list.Sum(l => l.EventParam2));
    }
}
