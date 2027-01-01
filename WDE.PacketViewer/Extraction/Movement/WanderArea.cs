using System;
using System.Collections.Generic;
using System.Linq;
using WDE.QueryGenerators.Models;

namespace WDE.PacketViewer.Extraction.Movement;

/// <summary>Where a creature with random movement went.</summary>
/// <param name="Home">the middle</param>
/// <param name="Distance">how far it goes from there, not more than spawns usually have</param>
/// <param name="Seen">how far it went</param>
public readonly record struct WanderArea(Vector3 Home, float Distance, float Seen)
{
    /// <summary>It roams further than random movement usually goes.</summary>
    public bool IsTooWide => Seen > Distance;

    /// <summary>With fewer moves it is not known whether they are random.</summary>
    public const int MinMoves = 4;
    /// <summary>The points further away than that part of them can be a chase.</summary>
    private const float UsualPart = 0.95f;
    /// <summary>Servers choose the distance evenly: the furthest place is about twice as far as the middle one, with few places a bit
    /// more. Beyond that something called the creature away.</summary>
    private const float OutsideFactor = 4;
    private const float MinDistance = 1;
    /// <summary>Some flying ones go about 100 yd far, nobody was seen going further.</summary>
    private const float MaxDistance = 120;

    public static bool Wanders(SniffedObject unit) => unit.RandomRatio > Extractors.PatrolExtractor.RandomMovementRatio ||
        unit.RandomRatio > PatrolPathFinder.UnclearRandomRatio && PatrolPathFinder.Find([unit]) is { IsWandering: true };

    /// <summary>null = the units did not wander. Nobody knows the home of a creature without a spawn: it is the point
    /// closest to the middle, because the middle itself can be in the ground.</summary>
    public static WanderArea? Of(IReadOnlyList<SniffedObject> units)
    {
        if (units.Sum(u => u.OwnMoves) < MinMoves || units.Any(u => u.Moves > 0 && !Wanders(u)))
            return null;
        var points = WithoutOutside(Points(units));
        if (points.Count == 0)
            return null;
        var home = MiddleOf(points);
        var seen = DistanceFrom(home, points);
        return new WanderArea(home, Math.Min(seen, MaxDistance), seen);
    }

    /// <summary>In yards.</summary>
    private const float StayYards = 40;
    private const int LeastTracks = 2;
    /// <summary>In percent of its points. The others can be the way there.</summary>
    private const int MostPoints = 80;

    /// <summary>It goes to others or runs after something, so its moves are not random. But it comes and goes in the same small area.</summary>
    /// <returns>the seen point closest to the middle. null = it only passed, or it is not known</returns>
    public static Vector3? StaysAround(SniffedObject unit)
    {
        var all = Points([unit]);
        var points = WithoutOutside(all);
        if (unit.Tracks.Count < LeastTracks || points.Count < MinMoves || !Amounts.IsAtLeast(points.Count, all.Count, MostPoints))
            return null;
        var home = MiddleOf(points);
        return points.TrueForAll(p => Vector3.Distance(p, home) <= StayYards) ? home : null;
    }

    /// <summary>The seen point closest to the middle of all, null = there are none.</summary>
    public static Vector3? MiddleOf(IReadOnlyList<SniffedObject> units) => WithoutOutside(Points(units)) is { Count: > 0 } points ? MiddleOf(points) : null;

    private static Vector3 MiddleOf(List<Vector3> points)
    {
        var middle = new Vector3(points.Average(p => p.X), points.Average(p => p.Y), points.Average(p => p.Z));
        return points.MinBy(p => Vector3.Distance(p, middle));
    }

    /// <summary>Random movement never chooses the same place again: where a creature comes back to, its home is.</summary>
    private const float SamePlaceYards = 0.5f;
    private const int HomeVisits = 2;

    /// <summary>In yards, only the numbers are rounded.</summary>
    private const float ExactlyThereYards = 0.1f;
    private const int LeastReturns = 2;
    /// <summary>One of so many points.</summary>
    private const int UsualReturns = 3;

    /// <summary>It comes back to exactly the same places again and again: a path which goes there, and no random movement.</summary>
    /// <param name="units">which moved a few times</param>
    /// <param name="spawn">of the database, everybody comes back there after a fight</param>
    public static bool ComesBackToPlaces(IReadOnlyList<SniffedObject> units, Vector3 spawn)
    {
        var places = new List<Vector3>();
        var (points, returns) = (0, 0);
        foreach (var track in units.SelectMany(u => u.Tracks))
        {
            Vector3? before = null;
            foreach (var point in track.Points.Select(p => p.Position).Where(p => Vector3.Distance(p, spawn) > SamePlaceYards))
            {
                if (before is { } last && Vector3.Distance(last, point) <= ExactlyThereYards)
                    continue;
                points++;
                if (places.Exists(p => Vector3.Distance(p, point) <= ExactlyThereYards))
                    returns++;
                else
                    places.Add(point);
                before = point;
            }
        }
        return returns >= LeastReturns && returns * UsualReturns >= points;
    }

    /// <param name="units">which wander</param>
    /// <param name="spawn">of the database</param>
    /// <returns>how far they go from the spawn, null = they did not come back to it</returns>
    public static float? DistanceFromSpawn(IReadOnlyList<SniffedObject> units, Vector3 spawn)
    {
        var points = Points(units);
        var visits = 0;
        for (int i = 0; i < points.Count; ++i)
            if (IsThere(points[i]) && (i == 0 || !IsThere(points[i - 1])))
                ++visits;
        return visits < HomeVisits ? null : Math.Min(DistanceFrom(spawn, WithoutOutside(points)), MaxDistance);

        bool IsThere(Vector3 point) => Vector3.Distance(point, spawn) <= SamePlaceYards;
    }

    private static float DistanceFrom(Vector3 home, List<Vector3> points)
    {
        var distances = points.Select(p => Vector3.Distance(p, home)).Order().ToList();
        return Math.Max(MathF.Ceiling(distances[(int)((distances.Count - 1) * UsualPart)]), MinDistance);
    }

    private static List<Vector3> WithoutOutside(List<Vector3> points)
    {
        if (points.Count == 0)
            return points;
        var middle = new Vector3(Median(points.Select(p => p.X)), Median(points.Select(p => p.Y)), Median(points.Select(p => p.Z)));
        var limit = Math.Max(Median(points.Select(p => Vector3.Distance(p, middle))), MinDistance) * OutsideFactor;
        return points.Where(p => Vector3.Distance(p, middle) <= limit).ToList();
    }

    private static float Median(IEnumerable<float> values)
    {
        var sorted = values.Order().ToList();
        return sorted[sorted.Count / 2];
    }

    private static List<Vector3> Points(IReadOnlyList<SniffedObject> units) =>
        units.SelectMany(u => u.Tracks).SelectMany(t => t.Points).Select(p => p.Position).ToList();
}
