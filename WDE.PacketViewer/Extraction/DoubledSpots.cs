using System;
using System.Collections.Generic;
using System.Linq;
using WDE.Common.Database;

namespace WDE.PacketViewer.Extraction;

/// <summary>A spot on which the database puts several creatures at once, while only one was ever there.</summary>
/// <param name="Spawns">all on the spot, by their guids</param>
/// <param name="Seen">the ones which were there, one after the other</param>
internal sealed record DoubledSpot(IReadOnlyList<ICreature> Spawns, IReadOnlyList<SniffedObject> Seen)
{
    /// <summary>One creature which was added again. Else each time one of several looks is chosen.</summary>
    public bool IsSameEntry => Spawns.All(s => s.Entry == Spawns[0].Entry);
}

/// <summary>Finds the spots of the database with one creature too many: two exactly on one spot are the same one, or two looks of it.</summary>
internal static class DoubledSpots
{
    /// <param name="units">the creatures which were seen</param>
    /// <param name="spawns">of the same maps</param>
    /// <param name="nameOf">of an entry</param>
    /// <param name="isChosen">something decides already if the spawn is there: a pool, an event</param>
    public static IEnumerable<DoubledSpot> Find(IReadOnlyList<SniffedObject> units, IEnumerable<ICreature> spawns, Func<uint, string?> nameOf, Func<uint, bool> isChosen)
    {
        var standing = units.Where(u => u is { IsSummon: false, IsPassenger: false, Position: not null }).ToList();
        var unitsOfCell = standing.ToLookup(u => SpotCell.Of(u.Map, u.Position!.Value));
        var spawnsOfCell = spawns.ToLookup(s => SpotCell.Of(s.Map, PositionOf(s)));
        var done = new HashSet<uint>();
        foreach (var unit in standing)
        {
            if (unit.DatabaseCreature is not { } spawn || spawn is ChosenCreature || Vector3.Distance(PositionOf(spawn), unit.Position!.Value) > SharedSpots.SameSpot || !done.Add(spawn.Guid))
                continue;
            var around = SpotCell.Of(spawn.Map, PositionOf(spawn)).Around().ToList();
            var there = around.SelectMany(c => spawnsOfCell[c]).Where(s => IsDouble(spawn, s, nameOf)).Prepend(spawn).DistinctBy(s => s.Guid).OrderBy(s => s.Guid).ToList();
            done.UnionWith(there.Select(s => s.Guid));
            if (there.Count < 2 || there.Exists(s => isChosen(s.Guid)))
                continue;
            var guids = there.Select(s => s.Guid).ToHashSet();
            // (one which walked away is still there)
            var seen = around.SelectMany(c => unitsOfCell[c]).Where(u => Vector3.Distance(u.Position!.Value, PositionOf(spawn)) <= SharedSpots.SameSpot)
                .Concat(standing.Where(u => u.DatabaseGuid is { } guid && guids.Contains(guid))).Distinct().ToList();
            if (!seen.Exists(one => seen.Exists(other => one != other && SniffExtractionContext.Overlap(one, other))))
                yield return new DoubledSpot(there, seen);
        }
    }

    private static Vector3 PositionOf(ICreature spawn) => new(spawn.X, spawn.Y, spawn.Z);

    /// <summary>The same name on the same spot, and nothing tells the server to show only one of them.</summary>
    private static bool IsDouble(ICreature spawn, ICreature other, Func<uint, string?> nameOf) => other.Guid != spawn.Guid && other.Map == spawn.Map
        && other.PhaseMask == spawn.PhaseMask && Equals(other.PhaseId, spawn.PhaseId) && other.PhaseGroup == spawn.PhaseGroup && other.SpawnMask == spawn.SpawnMask && other.Difficulties == spawn.Difficulties
        && Vector3.Distance(PositionOf(other), PositionOf(spawn)) <= SharedSpots.SameSpot && (other.Entry == spawn.Entry || nameOf(spawn.Entry) is { } name && nameOf(other.Entry) == name);
}
