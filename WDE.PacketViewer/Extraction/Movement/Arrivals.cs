using System.Collections.Generic;
using System.Linq;

namespace WDE.PacketViewer.Extraction.Movement;

/// <summary>Tells creatures which are on their way to their places, e.g. pirates who ride from their ship to where the last ones died:
/// where they appear nobody lives, and at their place they don't look as on the way.</summary>
/// <param name="creatures">of all sniffs</param>
internal sealed class Arrivals(IReadOnlyList<SniffedObject> creatures)
{
    /// <summary>In yards: they appear around the same point.</summary>
    private const float SamePlace = 8;
    /// <summary>With so many it makes no difference that nobody saw this one appear.</summary>
    private const int LeastWithoutSpawn = 2;

    private readonly Dictionary<uint, List<SniffedObject>> runs = creatures.GroupBy(c => c.Entry).Where(RunsAfterSpawn.IsUsual)
        .ToDictionary(g => g.Key, g => g.Where(RunsAfterSpawn.IsRun).ToList());

    /// <summary>It was seen on its way, or where the way of others begins.</summary>
    public bool Contains(SniffedObject creature) => runs.ContainsKey(creature.Entry) && (creature.Tracks.Count > 0 || creature.JumpsAtSpawn || CountFrom(creature) > 0);

    /// <returns>how many others of the entry appeared there and went away, 0 = the place is none from which they come</returns>
    public int CountFrom(SniffedObject creature)
    {
        if (creature.IsGameObject || creature.First.FirstPosition is not [var x, var y, var z] || !runs.TryGetValue(creature.Entry, out var others))
            return 0;
        var place = new Vector3(x, y, z);
        var count = others.Count(o => o != creature && o.Map == creature.Map && o.First.FirstPosition is [var ox, var oy, var oz] && Vector3.Distance(place, new Vector3(ox, oy, oz)) <= SamePlace);
        return creature.First.Spawned || count >= LeastWithoutSpawn ? count : 0;
    }
}
