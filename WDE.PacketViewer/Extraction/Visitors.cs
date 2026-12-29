using System.Collections.Generic;
using System.Linq;
using WDE.PacketViewer.Mcp.SniffEvents;

namespace WDE.PacketViewer.Extraction;

/// <summary>Tells the entries whose creatures or gameobjects come and leave again: visitors who fly in, actors of an event, machines which bring somebody.</summary>
public sealed class Visitors(IEnumerable<SniffedObject> objects)
{
    /// <summary>One or two can have been removed by anything.</summary>
    private const int MinLeft = 3;

    private readonly Dictionary<uint, Visits> visits = objects.GroupBy(c => c.Entry)
        .Select(same => (Entry: same.Key, Visits: new Visits(same.Count(Left), same.Count())))
        .Where(e => e.Visits.Left >= MinLeft && e.Visits.Left * 2 >= e.Visits.All).ToDictionary(e => e.Entry, e => e.Visits);

    /// <summary>null = they stay.</summary>
    public Visits? Of(uint entry) => visits.TryGetValue(entry, out var found) ? found : null;

    /// <summary>It vanished in sight, alive, and did not come back. (A change of the phase takes creatures away as well.)</summary>
    internal static bool Left(SniffedObject item) => item.Sightings.Exists(s => s.Info is { DespawnPacket: not null, Phases: null, TimesInRange: <= 1 }) &&
        item.Sightings.TrueForAll(s => !s.Info.EventCounts.ContainsKey(SniffEventType.Death));
}

/// <param name="Left">how many despawned in sight, alive</param>
/// <param name="All">who were seen</param>
public readonly record struct Visits(int Left, int All);
