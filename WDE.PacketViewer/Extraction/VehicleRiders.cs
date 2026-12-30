using System.Collections.Generic;
using System.Linq;
using WDE.PacketViewer.Mcp.SniffEvents;
using WDE.PacketViewer.Utils;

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

    /// <summary>A rider which is there already when the vehicle spawns sits on it at once.</summary>
    private const int LaterMs = 1000;
    /// <summary>What comes in sight closer than that was not there before. Farther away, a big vehicle can be seen before its riders.</summary>
    private const float NearYards = 60;

    /// <summary>The creature came to the vehicle by a script: it called the vehicle itself, or it got on later.</summary>
    /// <param name="events">of the sniff</param>
    /// <param name="objects">of the sniff, by their guids</param>
    /// <returns>the entries of the vehicles, each with the one of who got on</returns>
    public static HashSet<(uint Vehicle, uint Rider)> FindBoarding(IEnumerable<SniffEvent> events, IReadOnlyDictionary<string, SniffObjectInfo> objects)
    {
        var result = new HashSet<(uint, uint)>();
        foreach (var info in objects.Values)
            if (info.SummonedBy is { } by && objects.TryGetValue(by, out var summoner) && summoner is { IsCreature: true, Entry: not 0 } && info.IsCreature)
                result.Add((info.Entry, summoner.Entry));
        var since = new Dictionary<string, long>();
        // (one who came with the vehicle: so the others could have been seen then, too)
        var firstRiders = new Dictionary<string, long>();
        foreach (var e in events)
            switch (e)
            {
                case { Type: SniffEventType.Spawn or SniffEventType.InRange, Guid: { } guid }:
                    since[guid] = e.TimeMs;
                    if (objects.TryGetValue(guid, out var appeared) && appeared is { IsCreature: true, RidesOn: { } on } && e.Packet == appeared.FirstPacket)
                    {
                        var carrier = on.ToHexString();
                        // (it appeared on a vehicle which was there without it: somebody who gets on at a stop)
                        if (since.TryGetValue(carrier, out var carrierThere) && e.TimeMs - carrierThere >= LaterMs && objects.TryGetValue(carrier, out var ofCarrier)
                            && (e.Type == SniffEventType.Spawn || appeared.SeenFrom is [{ Distance: < NearYards }, ..] || firstRiders.TryGetValue(carrier, out var other) && other - carrierThere < LaterMs))
                            result.Add((ofCarrier.Entry, appeared.Entry));
                        firstRiders.TryAdd(carrier, e.TimeMs);
                    }
                    break;
                // (who had been on it before only comes back)
                case { Type: SniffEventType.VehicleEnter, IsOfCreature: true, Guid: { } rider, Entry: { } entry, Target: { } vehicle }:
                    if (since.TryGetValue(rider, out var there) && since.TryGetValue(vehicle, out var vehicleThere) && e.TimeMs - there >= LaterMs && e.TimeMs - vehicleThere >= LaterMs
                        && objects.TryGetValue(rider, out var ofRider) && ofRider.RidesOn == null && objects.TryGetValue(vehicle, out var ofVehicle))
                        result.Add((ofVehicle.Entry, entry));
                    break;
            }
        return result;
    }
}
