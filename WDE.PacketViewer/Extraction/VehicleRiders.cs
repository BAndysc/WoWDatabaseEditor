using System.Collections.Generic;
using System.Linq;

namespace WDE.PacketViewer.Extraction;

/// <summary>Finds who sits on the vehicles of an entry each time, so belongs to it.</summary>
public static class VehicleRiders
{
    /// <param name="Seat">of the vehicle</param>
    /// <param name="Rider">the entry of who sat there on most of the vehicles</param>
    /// <param name="Seen">on how many of the vehicles</param>
    /// <param name="Others">other entries which were seen there</param>
    public readonly record struct Place(int Seat, uint Rider, int Seen, IReadOnlyList<uint> Others);

    /// <param name="Vehicle">the guid of one vehicle of the entry</param>
    /// <param name="Seat">of the vehicle</param>
    /// <param name="Rider">the entry of who sat there</param>
    public readonly record struct Sighting(string Vehicle, int Seat, uint Rider);

    public static List<Place> Find(IEnumerable<Sighting> sightings)
    {
        var result = new List<Place>();
        foreach (var seat in sightings.Distinct().GroupBy(s => s.Seat).OrderBy(g => g.Key))
        {
            var riders = seat.GroupBy(s => s.Rider).OrderByDescending(g => g.Count()).ThenBy(g => g.Key).ToList();
            result.Add(new Place(seat.Key, riders[0].Key, riders[0].Count(), riders.Skip(1).Select(r => r.Key).ToList()));
        }
        return result;
    }
}
