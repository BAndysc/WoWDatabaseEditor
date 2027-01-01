using System.Collections.Generic;
using System.Linq;

namespace WDE.PacketViewer.Extraction.Movement;

/// <summary>A path which was only closed with what was seen of others.</summary>
/// <param name="Path">all of it</param>
/// <param name="Others">so many creatures of the entry showed the rest</param>
internal readonly record struct SharedRoute(PatrolPath Path, int Others);

/// <summary>Several creatures of an entry can walk one way, each seen on another part of it: together the parts show all of it.</summary>
/// <param name="walkers">of all entries, each with everything seen of it</param>
internal sealed class SharedRoutes(IEnumerable<IReadOnlyList<SniffedObject>> walkers)
{
    /// <summary>In percent of the places where it was: the way of somebody else only crosses or begins the same.</summary>
    private const int MostPlaces = 90;
    /// <summary>In yards, two passes differ by that.</summary>
    private const float OnWay = 3;
    /// <summary>In yards.</summary>
    private const float LeastCommonWay = 12;
    /// <summary>The search is slow, and what so many do not show nobody does.</summary>
    private const int MostOthers = 6;

    private readonly ILookup<uint, IReadOnlyList<SniffedObject>> ofEntry = walkers.Where(w => w.Count > 0).ToLookup(w => w[0].Entry);

    /// <param name="units">everything seen of one creature</param>
    /// <param name="path">the part of its path which it shows alone</param>
    /// <returns>null = the others don't close it</returns>
    public SharedRoute? Close(IReadOnlyList<SniffedObject> units, PatrolPath path)
    {
        if (path.Shape != PatrolShape.Partial || path.IsWandering)
            return null;
        var own = TracksOf(units);
        var others = ofEntry[units[0].Entry].Where(o => !ReferenceEquals(o, units) && o[0].Map == units[0].Map).Select(TracksOf)
            .Select(tracks => (Tracks: tracks, Common: CommonWay(tracks, path))).Where(o => o.Common >= LeastCommonWay).OrderByDescending(o => o.Common).Take(MostOthers);
        List<MovementTrack> together = [.. own];
        var count = 0;
        foreach (var (tracks, _) in others)
        {
            together.AddRange(tracks);
            ++count;
            if (PatrolPathFinder.Find(together, onlyWhole: true) is { Shape: not PatrolShape.Partial, HasUnseenEnd: false, Confidence: > ExtractionConfidence.Low } whole && whole.Length > path.Length && IsOn(whole, own) && IsOn(whole, together))
                return new SharedRoute(whole, count);
        }
        return null;
    }

    private static List<MovementTrack> TracksOf(IReadOnlyList<SniffedObject> units) => [.. units.SelectMany(u => u.Tracks)];

    /// <summary>In yards, how much of the movement goes along the path.</summary>
    private static float CommonWay(List<MovementTrack> tracks, PatrolPath path)
    {
        var length = 0f;
        foreach (var points in tracks.Select(t => t.Points))
            for (int i = 1; i < points.Count; ++i)
                if (PatrolPathFinder.DistanceTo(path.Points, points[i - 1].Position) <= OnWay && PatrolPathFinder.DistanceTo(path.Points, points[i].Position) <= OnWay)
                    length += Vector3.Distance(points[i - 1].Position, points[i].Position);
        return length;
    }

    private static bool IsOn(PatrolPath path, List<MovementTrack> tracks)
    {
        // (after its last point it goes to the first one)
        List<TrackPoint> lap = [.. path.Points, path.Points[0]];
        var places = tracks.SelectMany(t => t.Points).ToList();
        return Amounts.IsAtLeast(places.Count(p => PatrolPathFinder.DistanceTo(lap, p.Position) <= OnWay), places.Count, MostPlaces);
    }
}
