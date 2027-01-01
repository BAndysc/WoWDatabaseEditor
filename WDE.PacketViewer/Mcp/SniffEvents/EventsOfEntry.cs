using System.Collections.Generic;
using System.Linq;

namespace WDE.PacketViewer.Mcp.SniffEvents;

/// <summary>What the creatures of one entry do, and what goes on around them.</summary>
/// <param name="All">the events of the sniff, in the order of time</param>
/// <param name="Own">the ones of these creatures, in the same order</param>
public readonly record struct EventsOfEntry(IReadOnlyList<SniffEvent> All, IEnumerable<SniffEvent> Own)
{
    /// <param name="events">of the sniff, in the order of time</param>
    /// <param name="entry">of the creatures</param>
    public static EventsOfEntry Of(IReadOnlyList<SniffEvent> events, uint entry) => new(events, events.Where(e => e.IsOfCreature && e.Entry == entry));
}
