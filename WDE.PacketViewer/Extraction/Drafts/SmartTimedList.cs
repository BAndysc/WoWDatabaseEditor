using System.Collections.Generic;
using WDE.Common.Database;
using WDE.PacketViewer.Extraction.Drafts.Models;

namespace WDE.PacketViewer.Extraction.Drafts;

/// <summary>A list within an event can only be started by that event: as a script of its own several ones can do it.</summary>
internal static class SmartTimedList
{
    /// <param name="actions">of an event</param>
    /// <returns>the events of the script of the list, null = they are no list, or wait for more than the time</returns>
    public static List<SmartEvent>? From(IReadOnlyList<SmartAction> actions)
    {
        if (actions is not [{ Id: SmartActionType.BeginInlineActionList }, _, ..])
            return null;
        var events = new List<SmartEvent>();
        var (min, max) = (0L, 0L);
        var together = new List<SmartAction>();
        for (int i = 1; i < actions.Count; ++i)
        {
            var action = actions[i];
            if (action.Id == SmartActionType.After)
            {
                Flush();
                min += action.Params[0];
                max += action.Params[1];
            }
            else if (action.Id == SmartActionType.AfterMovement)
                return null;
            else
                together.Add(action);
        }
        Flush();
        return events;

        void Flush()
        {
            if (together.Count == 0)
                return;
            events.Add(new SmartEvent { Id = SmartEventType.UpdateInCombat, Params = [min, max, 0, 0], Actions = together });
            together = [];
            (min, max) = (0, 0);
        }
    }
}
