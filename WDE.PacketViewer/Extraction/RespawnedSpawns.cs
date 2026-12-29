using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using WDE.Common.Database;
using WDE.PacketViewer.Extraction.Extractors;

namespace WDE.PacketViewer.Extraction;

/// <summary>Tells the creatures which are only a known spawn that came back at another point of its area.</summary>
public sealed class RespawnedSpawns(IEnumerable<SniffedObject> creatures, IReadOnlyDictionary<uint, IReadOnlyList<ICreature>> databaseSpawns)
{
    /// <summary>So close to each other both are in sight, when both are there.</summary>
    private const float MaxYards = 30;

    /// <summary>All units of each spawn, the ones which were found to be its respawns as well.</summary>
    private readonly Dictionary<uint, List<SniffedObject>> unitsOfSpawn = creatures.Where(c => c.DatabaseCreature != null)
        .GroupBy(c => c.DatabaseCreature!.Guid).ToDictionary(g => g.Key, g => g.ToList());

    /// <summary>The closest spawn whose creature was seen in the same sniff, but never together with the one of the place.
    /// A spawn has one creature at a time: the next place gets it only when it was not there together with this one.</summary>
    public RespawnedSpawn? Find(SeenPlace place)
    {
        var item = place.Units[0];
        if (item.IsGameObject || !databaseSpawns.TryGetValue(item.Entry, out var spawns))
            return null;
        RespawnedSpawn? best = null;
        foreach (var spawn in spawns)
        {
            if (spawn.Map != item.Map || !unitsOfSpawn.TryGetValue(spawn.Guid, out var units))
                continue;
            var yards = Vector3.Distance(place.Position, new Vector3(spawn.X, spawn.Y, spawn.Z));
            if (yards <= MaxYards && yards < (best?.Yards ?? float.MaxValue) && CameAfter(units, place.Units))
                best = new RespawnedSpawn(spawn.Guid, yards);
        }
        if (best is { } found)
            unitsOfSpawn[found.Guid].AddRange(place.Units);
        return best;
    }

    private static bool CameAfter(List<SniffedObject> ofSpawn, List<SniffedObject> ofPlace) =>
        ofSpawn.Any(a => ofPlace.Any(b => a.Sightings.Any(s => b.Sightings.Any(o => o.Sniff == s.Sniff)))) &&
        !ofSpawn.Any(a => ofPlace.Any(b => SniffExtractionContext.Overlap(a, b)));
}

/// <param name="Guid">of the spawn in the database</param>
/// <param name="Yards">from the place where its creature was seen this time</param>
public readonly record struct RespawnedSpawn(uint Guid, float Yards);
