using System.Collections.Generic;

namespace WDE.PacketViewer.Extraction;

/// <summary>Finds who begins exactly where another one of its entry stood all the time: both are respawns on one spot, and it is their home, though nobody saw them appear.</summary>
internal sealed class SteadySpots
{
    private readonly record struct Stander(SniffedObject Unit, Vector3 Position);

    private readonly Dictionary<(uint Entry, SpotCell Cell), List<Stander>> standers = new();

    /// <param name="units">all of one kind</param>
    public SteadySpots(IEnumerable<SniffedObject> units)
    {
        foreach (var unit in units)
        {
            if (unit.IsSummon || unit.IsPassenger || unit.Moves > 0 || unit.Position is not { } at)
                continue;
            var key = (unit.Entry, SpotCell.Of(unit.Map, at));
            if (!standers.TryGetValue(key, out var there))
                there = standers[key] = [];
            there.Add(new Stander(unit, at));
        }
    }

    /// <summary>The first place of the unit is its home.</summary>
    public bool IsHomeOf(SniffedObject unit)
    {
        if (standers.Count == 0 || unit.Position is not { } position)
            return false;
        foreach (var cell in SpotCell.Of(unit.Map, position).Around())
            if (standers.TryGetValue((unit.Entry, cell), out var there))
                foreach (var (other, at) in there)
                    if (other != unit && Vector3.Distance(at, position) <= SharedSpots.SameSpot)
                        return true;
        return false;
    }
}
