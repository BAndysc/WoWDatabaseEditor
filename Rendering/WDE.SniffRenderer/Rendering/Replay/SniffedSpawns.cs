using WDE.MapSpawns.Models;

namespace WDE.SniffRenderer.Rendering;

/// <summary>Somebody who stands somewhere: a spawn of the database, or the place where the sniff saw an object first</summary>
public readonly record struct PlacedEntry(bool IsCreature, uint Entry, Vector3 Position);

/// <summary>Finds the spawns of the database which the sniff has too</summary>
public static class SniffedSpawns
{
    // an object doesn't move, a creature is often seen first somewhere on its way
    private const float ObjectDistance = 2;
    private const float CreatureDistance = 5;
    private const float WalkedDistance = 40;

    public static HashSet<SpawnRef> Find(IReadOnlyList<(SpawnRef Spawn, PlacedEntry Place)> spawns, IReadOnlyList<PlacedEntry> sniffed)
    {
        var found = new HashSet<SpawnRef>();
        var byEntry = spawns.ToLookup(x => (x.Place.IsCreature, x.Place.Entry));
        var walked = new List<PlacedEntry>();
        // the same spawn can be there a few times: whoever comes back after a death is somebody new
        foreach (var seen in sniffed)
        {
            if (Nearest(byEntry[(seen.IsCreature, seen.Entry)], seen, seen.IsCreature ? CreatureDistance : ObjectDistance, null) is { } spawn)
                found.Add(spawn);
            else if (seen.IsCreature)
                walked.Add(seen);
        }
        foreach (var seen in walked)
        {
            if (Nearest(byEntry[(true, seen.Entry)], seen, WalkedDistance, found) is { } spawn)
                found.Add(spawn);
        }
        return found;
    }

    private static SpawnRef? Nearest(IEnumerable<(SpawnRef Spawn, PlacedEntry Place)> spawns, in PlacedEntry seen, float distance, HashSet<SpawnRef>? taken)
    {
        SpawnRef? nearest = null;
        float best = distance * distance;
        foreach (var (spawn, place) in spawns)
        {
            float squared = Vector3.DistanceSquared(place.Position, seen.Position);
            if (squared > best || taken != null && taken.Contains(spawn))
                continue;
            best = squared;
            nearest = spawn;
        }
        return nearest;
    }
}
