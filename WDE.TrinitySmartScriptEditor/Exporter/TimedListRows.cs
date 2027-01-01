using System.Collections.Generic;
using WDE.Common.Database;
using WDE.SmartScriptEditor.Models;

namespace WDE.TrinitySmartScriptEditor.Exporter;

/// <summary>
/// The cores check the chance, the phases and the "while charmed" flag of every row of a timed action list,
/// while actions of an event of the editor share them.
/// </summary>
public static class TimedListRows
{
    /// <summary>can the row be one more action of the event?</summary>
    public static bool Joins(ISmartScriptLine row, SmartEvent @event) =>
        row.EventParam1 == 0 && row.EventParam2 == 0 &&
        AlwaysHappens(row.EventChance) && AlwaysHappens(@event.Chance.Value) &&
        row.EventPhaseMask == @event.Phases.Value &&
        (!WhileCharmed(row.EventFlags) || WhileCharmed(@event.Flags.Value));

    /// <summary>can the whole list be a part of the event which calls it?</summary>
    public static bool CanBeInlined(IReadOnlyList<ISmartScriptLine> list, SmartEvent caller)
    {
        foreach (var row in list)
        {
            if (!AlwaysHappens(row.EventChance) || row.EventPhaseMask != 0 ||
                WhileCharmed(row.EventFlags) && !WhileCharmed(caller.Flags.Value))
                return false;
        }
        return true;
    }

    /// <summary>the cores don't roll a chance of 0</summary>
    private static bool AlwaysHappens(long chance) => chance is 0 or >= 100;

    private static bool WhileCharmed(long flags) => (flags & SmartConstants.EventFlagWhileCharmed) != 0;
}
