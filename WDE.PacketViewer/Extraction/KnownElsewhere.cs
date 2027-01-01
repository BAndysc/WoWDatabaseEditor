using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using WDE.Common.Database;
using WDE.PacketViewer.Extraction.Extractors;
using WDE.PacketViewer.Extraction.Formations;
using WDE.PacketViewer.Extraction.Movement;

namespace WDE.PacketViewer.Extraction;

/// <summary>Tells the creatures without a spawn next to them which the database has nevertheless: it walks the path of a spawn, or another creature of a
/// spawn with several stands there.</summary>
internal sealed class KnownElsewhere(IReadOnlyList<SniffedObject> creatures, IReadOnlyDictionary<uint, IReadOnlyList<ICreature>> spawnsOfEntry, SharedSpots spots, SpawnPaths paths, SpawnFormations formations, CreatureAddons addons, ScriptedPaths? scripts = null)
{
    /// <summary>So close to the path it is on it.</summary>
    private const float OnPath = 3;
    /// <summary>One place is only enough when it is the very point.</summary>
    private const float AtPoint = 0.5f;
    /// <summary>Who hovers is told so much above its point at most.</summary>
    private const float Hovering = 2;
    /// <summary>In percent of the places where it was seen.</summary>
    private const int MostPlaces = 90;
    private const int EnoughPlaces = 4;
    /// <summary>With fewer places all have to be on the path, and so far from each other: by chance one is.</summary>
    private const float FarPlaces = 15;

    private readonly record struct WalkedPath(ICreature Spawn, List<TrackPoint> Points);

    private readonly Dictionary<uint, List<WalkedPath>> pathsOfEntry = new();
    private readonly ILookup<uint, SniffedObject> unitsOfSpawn = creatures.Where(c => c.DatabaseCreature != null).ToLookup(c => c.DatabaseCreature!.Guid);

    /// <returns>why it is no new spawn, null = nothing tells that</returns>
    public async Task<string?> Find(SeenPlace place)
    {
        if (place.Units.TrueForAll(u => u.First.WasDeadAtFirst))
            return "It was dead already when it came into sight: it can have died far from its home";
        if (await FindPath(place) is { } walked)
            return $"It walks the path of the spawn {walked}, which was not seen at the same time: probably it is that one";
        if (await FindPathPoint(place) is { } waiting)
            return $"It stands exactly at a point of the path of the spawn {waiting}, which was not seen at the same time: probably it is that one, and waits there";
        if (spots.Of(place) is { Spawn: var other, Known: var entries })
            return $"The spawn {other.Guid} of the entry {string.Join(", ", entries)} stands on exactly the same spot, and that creature was not there: rather one spawn on which one of them appears";
        return null;
    }

    private async Task<uint?> FindPath(SeenPlace place)
    {
        var item = place.Units[0];
        // each on its own: another one which wanders can be seen at the same place
        var seen = place.Units.Select(u => u.Tracks.SelectMany(t => t.Points).Select(p => p.Position).Concat(u.Sightings.Select(s => s.Info.FirstPosition).OfType<float[]>().Select(p => new Vector3(p[0], p[1], p[2]))).ToList())
            .Where(IsEnough).ToList();
        if (seen.Count == 0)
            return null;
        foreach (var (spawn, points) in await PathsOf(item.Entry))
            if (spawn.Map == item.Map && !WasThere(spawn.Guid, place)
                && seen.Exists(way => Amounts.IsAtLeast(way.Count(p => PatrolPathFinder.DistanceTo(points, p) <= OnPath), way.Count, way.Count >= EnoughPlaces ? MostPlaces : 100)))
                return spawn.Guid;
        return null;
    }

    /// <summary>The path of somebody who only stood while it was seen.</summary>
    private async Task<uint?> FindPathPoint(SeenPlace place)
    {
        var item = place.Units[0];
        if (place.Units.Exists(u => u.Moves > 0))
            return null;
        foreach (var (spawn, points) in await PathsOf(item.Entry))
            if (spawn.Map == item.Map && !WasThere(spawn.Guid, place) && points.Exists(p => IsAt(p.Position, place.Position)))
                return spawn.Guid;
        return null;
    }

    private static bool IsAt(Vector3 point, Vector3 place) => MathF.Abs(point.Z - place.Z) <= Hovering && Vector3.Distance(point with { Z = 0 }, place with { Z = 0 }) <= AtPoint;

    private async Task<List<WalkedPath>> PathsOf(uint entry)
    {
        if (!pathsOfEntry.TryGetValue(entry, out var ofEntry))
            pathsOfEntry[entry] = ofEntry = await LoadPaths(entry);
        return ofEntry;
    }

    private static bool IsEnough(List<Vector3> way) => way.Count >= EnoughPlaces || way.Exists(p => Vector3.Distance(p, way[0]) >= FarPlaces);

    private async Task<List<WalkedPath>> LoadPaths(uint entry)
    {
        var result = new List<WalkedPath>();
        foreach (var spawn in spawnsOfEntry.GetValueOrDefault(entry) ?? [])
            if (spawn.MovementType.HasPath() && await paths.Of(spawn, formations, addons) is { Points: { Count: > 1 } points })
                result.Add(new WalkedPath(spawn, [.. points.Select(p => new TrackPoint(p.Position)), new TrackPoint(points[0].Position)]));
        // (whoever was seen is not the one which waits somewhere on such a path)
        var unseen = (spawnsOfEntry.GetValueOrDefault(entry) ?? []).Where(s => !unitsOfSpawn.Contains(s.Guid)).ToList();
        if (scripts != null && unseen.Count > 0)
            foreach (var (guid, points) in await scripts.StartedBy(entry, [.. unseen.Select(s => s.Guid)]))
                if ((guid == null ? unseen[0] : unseen.Find(s => s.Guid == guid)) is { } spawn)
                    result.Add(new WalkedPath(spawn, [.. points.Select(p => new TrackPoint(p))]));
        return result;
    }

    private bool WasThere(uint spawn, SeenPlace place) => unitsOfSpawn[spawn].Any(u => place.Units.Any(p => SniffExtractionContext.Overlap(u, p)));
}
