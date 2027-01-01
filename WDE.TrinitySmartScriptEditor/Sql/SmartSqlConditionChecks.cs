using System.Collections.Generic;
using System.Linq;
using WDE.Common.Database;
using WDE.SmartScriptEditor.Models;

namespace WDE.TrinitySmartScriptEditor.Sql;

/// <summary>Conditions know a row of a script only by its id: they stay behind, and then belong to another row, when a script is replaced.</summary>
public static class SmartSqlConditionChecks
{
    /// <summary>The source group of a condition is the id of the row + 1.</summary>
    public const int GroupOffset = 1;

    /// <param name="added">rows which have conditions in the SQL</param>
    /// <param name="kept">rows which have conditions in the database, and the SQL doesn't delete them</param>
    /// <param name="before">the script in the database</param>
    /// <param name="after">the script after the SQL</param>
    public static IEnumerable<string> ProblemsOf(IEnumerable<int> added, IEnumerable<int> kept, IReadOnlyList<ISmartScriptLine> before, IReadOnlyList<ISmartScriptLine> after)
    {
        foreach (var id in added.Distinct().Where(id => !after.Any(l => l.Id == id)))
            yield return $"The SQL adds a condition with the SourceGroup {id + GroupOffset}, which is for the row {id}, but there is no such row: the SourceGroup is the id of the row + {GroupOffset}";
        foreach (var id in kept.Distinct())
        {
            if (before.FirstOrDefault(l => l.Id == id) is not { } old)
                continue;
            if (after.FirstOrDefault(l => l.Id == id) is not { } now)
                yield return $"The condition of the old row {id} (SourceGroup {id + GroupOffset}) stays in the database, but the row is gone: delete it, too";
            else if (!IsSame(old, now))
                yield return $"The condition of the old row {id} (SourceGroup {id + GroupOffset}) stays in the database and now belongs to the new row {id}, which does something else: if it does not fit there, delete it or write it again for the right row";
        }
        foreach (var id in added.Distinct())
            if (after.FirstOrDefault(l => l.Id == id) is { EventType: SmartConstants.EventLink })
                yield return $"The SQL adds a condition for the row {id}, which is run by a link: the core doesn't check conditions there, it has to be at the row which links to it";
    }

    private static bool IsSame(ISmartScriptLine a, ISmartScriptLine b) =>
        a.EventType == b.EventType && a.EventParam1 == b.EventParam1 && a.ActionType == b.ActionType && a.ActionParam1 == b.ActionParam1;
}
