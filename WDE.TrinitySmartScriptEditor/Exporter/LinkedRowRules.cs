using System.Collections.Generic;
using WDE.Common.Database;
using WDE.SmartScriptEditor.Models;

namespace WDE.TrinitySmartScriptEditor.Exporter;

/// <summary>
/// Tells which linked rows can't be just another action of the event they are linked to.
/// The cores check the phases and the "not repeatable" flag of every row, also of a linked one.
/// </summary>
public class LinkedRowRules
{
    private readonly HashSet<SmartEvent> changedPhase = new();

    public bool NeedsOwnEvent(ISmartScriptLine linked, SmartEvent parent)
    {
        if (linked.EventType != SmartConstants.EventLink)
            return false;

        bool runsOnce = (linked.EventFlags & SmartConstants.EventFlagNotRepeatable) != 0;
        bool parentRunsOnce = (parent.Flags.Value & SmartConstants.EventFlagNotRepeatable) != 0;
        if (runsOnce && !parentRunsOnce)
            return true;

        long phases = linked.EventPhaseMask;
        if (phases == 0)
            return false;

        long parentPhases = parent.Phases.Value;
        return parentPhases == 0 || (parentPhases & ~phases) != 0 || changedPhase.Contains(parent);
    }

    /// <summary>a row can link to one with a smaller id: such rows are moved behind the row which starts them</summary>
    public static IReadOnlyList<ISmartScriptLine> LinkedAfterParents(IReadOnlyList<ISmartScriptLine> lines)
    {
        bool anyBackwards = false;
        var lastParentOf = new Dictionary<int, int>(); // id of a linked row -> index of the last row which links to it
        for (var i = 0; i < lines.Count; i++)
        {
            if (lines[i].Link <= 0)
                continue;
            lastParentOf[lines[i].Link] = i;
            anyBackwards |= lines[i].Link < lines[i].Id;
        }

        if (!anyBackwards)
            return lines;

        var added = new bool[lines.Count];
        var waiting = new Dictionary<int, List<int>>();
        var ordered = new List<ISmartScriptLine>(lines.Count);
        for (var i = 0; i < lines.Count; i++)
        {
            if (lines[i].EventType == SmartConstants.EventLink && lastParentOf.TryGetValue(lines[i].Id, out var parent) && !added[parent])
            {
                if (!waiting.TryGetValue(lines[i].Id, out var rows))
                    waiting[lines[i].Id] = rows = new();
                rows.Add(i);
            }
            else
                Add(i);
        }

        // rows which link to each other in a circle never get a turn
        foreach (var rows in waiting.Values)
        {
            foreach (var row in rows)
                ordered.Add(lines[row]);
        }
        return ordered;

        void Add(int index)
        {
            added[index] = true;
            ordered.Add(lines[index]);
            int link = lines[index].Link;
            if (link > 0 && lastParentOf[link] == index && waiting.Remove(link, out var rows))
            {
                foreach (var row in rows)
                    Add(row);
            }
        }
    }

    /// <summary>has to be called for each row, in order, with the event it belongs to</summary>
    public void Ran(ISmartScriptLine line, SmartEvent @event)
    {
        if (line.ActionType is SmartConstants.ActionSetEventPhase or SmartConstants.ActionIncEventPhase
            or SmartConstants.ActionRandomPhase or SmartConstants.ActionRandomPhaseRange)
            changedPhase.Add(@event);
    }
}
