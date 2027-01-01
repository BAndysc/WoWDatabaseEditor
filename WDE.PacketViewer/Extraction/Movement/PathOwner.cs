using System.Collections.Generic;
using System.Linq;
using WDE.PacketViewer.Mcp.SniffEvents;

namespace WDE.PacketViewer.Extraction.Movement;

/// <summary>Tells when the creature with a path is maybe another one than the spawn which it was taken for.</summary>
internal static class PathOwner
{
    /// <summary>Who stands so long does not walk on a path.</summary>
    private const int StandsSeconds = 60;
    /// <summary>In yards: a spawn stands on its path, or a few steps beside it.</summary>
    private const float BesidePath = 15;

    /// <param name="sniffs">with the creatures</param>
    /// <param name="creatures">all which were seen</param>
    /// <param name="spawn">the guid in the database</param>
    /// <param name="walkers">the ones with the path</param>
    /// <returns>another creature at the place of the spawn, which only stood there. null = there is none</returns>
    public static SniffedObject? WhoStandsThere(IReadOnlyList<SniffEventCollector> sniffs, IEnumerable<SniffedObject> creatures, uint spawn, IReadOnlyCollection<SniffedObject> walkers) =>
        creatures.FirstOrDefault(c => c.DatabaseGuid == spawn && c is { Moves: 0, Position: { } place } && !walkers.Contains(c) && ShortStops.SecondsInSight(sniffs, new SeenPlace(place, [c])) >= StandsSeconds);

    /// <summary>In yards: the points of the same path are not exactly the same in two sniffs.</summary>
    private const float SamePath = 5;
    /// <summary>In percent: so many points of a way are on the other one.</summary>
    private const int MostPoints = 90;

    /// <param name="path">which was seen</param>
    /// <param name="known">the points of a path of the database</param>
    /// <returns>it goes nowhere else</returns>
    public static bool IsOn(PatrolPath path, IReadOnlyList<Vector3> known) => IsOn([.. path.Points.Select(p => p.Position)], known);

    internal static bool IsOn(IReadOnlyList<Vector3> way, IReadOnlyList<Vector3> known)
    {
        // (a closed path goes back to its first point)
        List<TrackPoint> all = [.. known.Append(known[0]).Select(p => new TrackPoint(p, 0, null))];
        return Amounts.IsAtLeast(way.Count(p => PatrolPathFinder.DistanceTo(all, p) <= SamePath), way.Count, MostPoints);
    }

    /// <summary>The path of the database is the seen one, or more of it: writing the seen one would only lose something.</summary>
    /// <param name="path">which was seen</param>
    /// <param name="points">what would be written</param>
    /// <param name="known">the points of the path which the spawn has</param>
    public static bool IsInDatabase(PatrolPath path, IReadOnlyList<TrackPoint> points, IReadOnlyList<SpawnPathPoint> known)
    {
        List<Vector3> old = [.. known.Select(p => p.Position)], seen = [.. points.Select(p => p.Position)];
        if (!IsOn(seen, old))
            return false;
        // (it was seen waiting, and never does in the database)
        return path.Shape == PatrolShape.Partial || IsOn(old, seen) && (points.All(p => p.WaitMs is null or 0) || known.Any(p => p.WaitMs > 0));
    }

    /// <summary>In yards: it stands exactly where the path has the point.</summary>
    private const float SameStop = 2;

    /// <summary>A stop of the known path where the creature was seen standing, but the new one doesn't wait there: in a tower with several floors only a part of the round can look like all of it.</summary>
    /// <param name="tracks">of the creature</param>
    /// <param name="points">what would be written</param>
    /// <param name="known">the points of the path which the spawn has</param>
    /// <returns>null = nothing is lost</returns>
    public static Vector3? LostStop(IEnumerable<MovementTrack> tracks, IReadOnlyList<TrackPoint> points, IReadOnlyList<SpawnPathPoint> known)
    {
        // (the time of a stop is unknown where the track begins or ends)
        List<Vector3> stood = [.. tracks.Where(t => !t.IsCyclic).SelectMany(t => t.Points).Where(p => p.WaitMs is null or > 0).Select(p => p.Position)];
        foreach (var stop in known)
            if (stop.WaitMs > 0 && stood.Exists(at => Vector3.Distance(at, stop.Position) <= SameStop) && !points.Any(p => p.WaitMs is null or > 0 && Vector3.Distance(p.Position, stop.Position) <= SamePath))
                return stop.Position;
        return null;
    }

    /// <returns>how many yards are between them, null = it is on the path</returns>
    public static float? YardsBeside(PatrolPath path, Vector3 spawn) => path.DistanceTo(spawn) is > BesidePath and var yards ? yards : null;
}
