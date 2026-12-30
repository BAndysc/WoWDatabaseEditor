using System.Collections.Generic;
using System.Linq;
using WDE.PacketViewer.Extraction.Movement;

namespace WDE.PacketViewer.Extraction;

/// <summary>Creatures of spawns which were only seen in fights: where they were tells nothing about their homes, so one suggestion of the entry tells all of them.</summary>
internal sealed class SeenFighters
{
    /// <param name="Place">of the fight</param>
    /// <param name="Spawn">the closest one of the entry which was not seen, null = all around were</param>
    private readonly record struct Fighter(SeenPlace Place, uint? Spawn);

    private readonly Dictionary<(uint Entry, int Map), List<Fighter>> fighters = new();

    public void Add(SeenPlace place, uint? spawn)
    {
        var key = (place.Units[0].Entry, place.Units[0].Map);
        if (!fighters.TryGetValue(key, out var ofEntry))
            fighters[key] = ofEntry = [];
        ofEntry.Add(new Fighter(place, spawn));
    }

    /// <summary>One suggestion per entry, without SQL.</summary>
    public IEnumerable<SniffCandidate> Suggest(string kind) => fighters.Values.Select(ofEntry => Suggest(kind, ofEntry));

    private static SniffCandidate Suggest(string kind, List<Fighter> ofEntry)
    {
        var (item, position) = (ofEntry[0].Place.Units[0], ofEntry[0].Place.Position);
        var units = ofEntry.SelectMany(f => f.Place.Units).ToList();
        List<string> notes = ["They were in a fight already when they came into sight, and nobody saw them go home: nothing is written for them, a new spawn would stand where the fight was"];
        if (ofEntry.Select(f => f.Spawn).OfType<uint>().Distinct().Order().ToList() is { Count: > 0 } spawns)
            notes.Add($"Probably {(spawns.Count == 1 ? "one is the spawn" : "some are the spawns")} {spawns.First(ShownItems.InNote)}, which {(spawns.Count == 1 ? "was" : "were")} not seen elsewhere");
        return new SniffCandidate
        {
            Id = $"{kind}:fighters:{item.Entry}:{item.Map}", Kind = kind, Entry = item.Entry, Confidence = ExtractionConfidence.Low, Notes = notes,
            SniffGuids = [.. units.Select(u => u.GuidString).Take(SniffCandidate.MaxGuids)], Packets = [.. units.Select(u => u.First.FirstPacket).Distinct().Order().Take(SniffCandidate.MaxPackets)],
            Title = $"{item.Name} ({item.Entry}): {units.Count} without a known spawn {(units.Count == 1 ? "was" : "were")} only seen fighting (first at {position.X:0} {position.Y:0} {position.Z:0}, map {item.Map})",
            Details = new { map = item.Map, places = ofEntry.Select(f => new { x = f.Place.Position.X, y = f.Place.Position.Y, z = f.Place.Position.Z, packet = f.Place.Units[0].First.FirstPacket, spawn = f.Spawn }) }
        };
    }
}
