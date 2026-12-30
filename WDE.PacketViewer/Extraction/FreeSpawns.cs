using System;
using System.Collections.Generic;
using System.Linq;
using WDE.PacketViewer.Extraction.Pools;

namespace WDE.PacketViewer.Extraction;

/// <param name="Guid">of a spawn which was not seen</param>
/// <param name="Yards">from what was seen, at its closest</param>
/// <param name="YardsAtFirst">from where it was seen first</param>
internal readonly record struct FreeSpawn(uint Guid, float Yards, float YardsAtFirst)
{
    private const float SameDistance = 3;

    /// <summary>e.g. "18 yd from its way (45 yd from here)"</summary>
    public string Distance => YardsAtFirst - Yards < SameDistance ? $"{Yards:0} yd away" : $"{Yards:0} yd from its way ({YardsAtFirst:0} yd from here)";
}

/// <summary>Tells which spawns that nobody was matched to are maybe the creatures without a spawn. Each is the one of the closest creature: two which were there at once can't both be it.</summary>
/// <param name="freeOf">the spawns of the entry of one which it can be, and which were not seen</param>
/// <param name="farthest">in yards: further away it is another one</param>
internal sealed class FreeSpawns(Func<SniffedObject, IEnumerable<PlacedSpawn>> freeOf, float farthest)
{
    private readonly record struct Pair(SniffedObject Unit, FreeSpawn Spawn);

    private readonly Dictionary<SniffedObject, FreeSpawn> spawnOf = [];

    /// <param name="units">all of one entry without a spawn</param>
    public void Add(IEnumerable<SniffedObject> units)
    {
        var pairs = units.SelectMany(unit => freeOf(unit).Select(spawn => new Pair(unit, new FreeSpawn(spawn.Guid, Yards(unit, spawn.Position), unit.Position is { } first ? Vector3.Distance(first, spawn.Position) : float.MaxValue))))
            .Where(pair => pair.Spawn.Yards <= farthest).OrderBy(pair => pair.Spawn.Yards);
        var taken = new Dictionary<uint, List<SniffedObject>>();
        foreach (var (unit, spawn) in pairs)
        {
            if (spawnOf.ContainsKey(unit))
                continue;
            if (!taken.TryGetValue(spawn.Guid, out var others))
                taken[spawn.Guid] = others = [];
            // (one after the other it can be the same, after a respawn)
            if (others.Exists(other => SniffExtractionContext.Overlap(other, unit)))
                continue;
            others.Add(unit);
            spawnOf[unit] = spawn;
        }
    }

    /// <returns>null = no free one is left for it</returns>
    public FreeSpawn? Of(SeenPlace place) => place.Units.Where(spawnOf.ContainsKey).Select(unit => (FreeSpawn?)spawnOf[unit]).MinBy(spawn => spawn!.Value.Yards);

    /// <summary>From the closest place where it was seen.</summary>
    private static float Yards(SniffedObject unit, Vector3 spawn)
    {
        var yards = unit.Position is { } first ? Vector3.Distance(first, spawn) : float.MaxValue;
        foreach (var track in unit.Tracks)
            foreach (var point in track.Points)
                yards = MathF.Min(yards, Vector3.Distance(point.Position, spawn));
        return yards;
    }
}
