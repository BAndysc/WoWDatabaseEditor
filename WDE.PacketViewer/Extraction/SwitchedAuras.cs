using System.Collections.Generic;
using System.Linq;
using WDE.PacketViewer.Mcp.SniffEvents;

namespace WDE.PacketViewer.Extraction;

/// <summary>Auras which creatures lose and get again while nothing happens to them: something they do now and then, and no part of their look.
/// One of them may be seen when it loses the aura, and another one when it gets it.</summary>
public sealed class SwitchedAuras
{
    private readonly record struct AuraOfEntry(uint Entry, uint Spell);

    /// <summary>The server gives the auras a moment after the creature is there, or is out of a fight.</summary>
    private const int ArrivalTime = 5000;

    private const long Busy = long.MaxValue;

    private readonly HashSet<AuraOfEntry> switched;

    public SwitchedAuras(IEnumerable<IReadOnlyList<SniffEvent>> sniffs)
    {
        HashSet<AuraOfEntry> lost = [], got = [];
        var arrivals = new Dictionary<string, long>();
        foreach (var events in sniffs)
        {
            arrivals.Clear();
            foreach (var e in events)
            {
                if (!e.IsOfCreature || e is not { Guid: { } guid, Entry: { } entry })
                    continue;
                if (e.Type is SniffEventType.CombatEnter or SniffEventType.Death)
                    arrivals[guid] = Busy;
                else if (e.Type is SniffEventType.CombatExit or SniffEventType.InRange or SniffEventType.Spawn)
                    arrivals[guid] = e.TimeMs;
                else if (e is { Type: SniffEventType.AuraRemoved or SniffEventType.AuraApplied, Spell: { } spell } && (!arrivals.TryGetValue(guid, out var arrival) || e.TimeMs - arrival > ArrivalTime))
                    (e.Type == SniffEventType.AuraRemoved ? lost : got).Add(new AuraOfEntry(entry, spell));
            }
        }
        lost.IntersectWith(got);
        switched = lost;
    }

    public bool Contains(uint entry, uint spell) => switched.Contains(new AuraOfEntry(entry, spell));

    /// <summary>One of the creatures does it.</summary>
    public IReadOnlySet<uint> Of(IEnumerable<SniffedObject> units)
    {
        var entries = units.Select(u => u.Entry).ToHashSet();
        return switched.Where(s => entries.Contains(s.Entry)).Select(s => s.Spell).ToHashSet();
    }
}
