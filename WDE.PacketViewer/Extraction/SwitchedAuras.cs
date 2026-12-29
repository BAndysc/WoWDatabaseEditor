using System.Collections.Generic;
using System.Linq;
using WDE.PacketViewer.Mcp.SniffEvents;

namespace WDE.PacketViewer.Extraction;

/// <summary>Auras which creatures lose and get again while nothing happens to them: something they do now and then, and no part of their look.</summary>
public sealed class SwitchedAuras
{
    private readonly HashSet<(string Guid, uint Spell)> switched = [];

    public SwitchedAuras(IEnumerable<IReadOnlyList<SniffEvent>> sniffs)
    {
        var lost = new HashSet<(string, uint)>();
        foreach (var events in sniffs)
        {
            lost.Clear();
            foreach (var e in events)
            {
                if (!e.IsOfCreature || e.Guid is not { } guid)
                    continue;
                // the server gives the auras again after a fight, and to the ones which come back into sight
                if (e.Type is SniffEventType.CombatEnter or SniffEventType.CombatExit or SniffEventType.Death or SniffEventType.InRange or SniffEventType.Spawn or SniffEventType.OutOfRange)
                    lost.RemoveWhere(l => l.Item1 == guid);
                else if (e is { Type: SniffEventType.AuraRemoved, Spell: { } removed })
                    lost.Add((guid, removed));
                else if (e is { Type: SniffEventType.AuraApplied, Spell: { } applied } && lost.Contains((guid, applied)))
                    switched.Add((guid, applied));
            }
        }
    }

    public bool Contains(string guid, uint spell) => switched.Contains((guid, spell));

    /// <summary>One of the creatures does it.</summary>
    public IReadOnlySet<uint> Of(IEnumerable<SniffedObject> units)
    {
        var guids = units.Select(u => u.GuidString).ToHashSet();
        return switched.Where(s => guids.Contains(s.Guid)).Select(s => s.Spell).ToHashSet();
    }
}
