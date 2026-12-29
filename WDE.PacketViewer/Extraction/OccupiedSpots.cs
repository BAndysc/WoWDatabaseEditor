using System;
using System.Collections.Generic;
using System.Linq;

namespace WDE.PacketViewer.Extraction;

/// <summary>Finds the spawns on whose exact spot another entry stood: one of several was chosen there, and it is no spawn of a third one some yards away.</summary>
internal sealed class OccupiedSpots
{
    private readonly record struct Stander(SniffedObject Unit, Vector3 Position);

    private readonly Dictionary<SpotCell, List<Stander>> standers = new();

    /// <param name="units">all of one kind</param>
    /// <param name="homesOf">where the spawns of the entry of one are</param>
    public OccupiedSpots(IEnumerable<SniffedObject> units, Func<SniffedObject, IEnumerable<Vector3>> homesOf)
    {
        foreach (var unit in units)
        {
            if (unit.IsSummon || unit.IsPassenger || unit.Moves > 0 || unit.Position is not { } at || homesOf(unit).Any(home => Vector3.Distance(home, at) <= SharedSpots.SameSpot))
                continue;
            var cell = SpotCell.Of(unit.Map, at);
            if (!standers.TryGetValue(cell, out var there))
                there = standers[cell] = [];
            there.Add(new Stander(unit, at));
        }
    }

    /// <summary>Another one without a spawn of its own stood on the spot while the unit was somewhere else.</summary>
    public bool IsTakenFrom(SniffedObject unit, Vector3 spot)
    {
        if (standers.Count == 0)
            return false;
        foreach (var cell in SpotCell.Of(unit.Map, spot).Around())
            if (standers.TryGetValue(cell, out var there))
                foreach (var (other, at) in there)
                    if (other.Entry != unit.Entry && Vector3.Distance(at, spot) <= SharedSpots.SameSpot && SniffExtractionContext.Overlap(other, unit))
                        return true;
        return false;
    }
}
