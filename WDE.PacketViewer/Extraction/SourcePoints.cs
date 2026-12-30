using System.Collections.Generic;
using System.Linq;

namespace WDE.PacketViewer.Extraction;

/// <summary>A point on which several of one entry stood at once.</summary>
/// <param name="Places">without spawns, in the order they were seen</param>
internal sealed record SourcePoint(IReadOnlyList<SeenPlace> Places)
{
    public int Seen => Places.Sum(p => p.Units.Count);

    public string Note => $"{Seen} of them were seen on this very point, {Places.Count} or more at once: no spawns stand like that. An event or a script lets them appear here again and again, e.g. the attackers of a battle. " +
        "Nothing is written for them, look what sends them";
}

/// <summary>Finds the points from which an event sends one creature after the other: they are no spawns, and one suggestion tells all about each point.</summary>
internal sealed class SourcePoints
{
    /// <summary>Two can be of two phases, or one was added by mistake.</summary>
    private const int LeastPlaces = 3;

    private readonly Dictionary<SeenPlace, SourcePoint> pointOf = [];

    public SourcePoints(IEnumerable<SeenPlace> places)
    {
        foreach (var ofEntry in places.Where(p => !p.Units[0].IsGameObject).GroupBy(p => (p.Units[0].Entry, p.Units[0].Map)))
        {
            var points = new List<List<SeenPlace>>();
            foreach (var place in ofEntry)
                if (points.Find(p => Vector3.Distance(p[0].Position, place.Position) <= SpawnDoubts.SameSpot) is { } same)
                    same.Add(place);
                else
                    points.Add([place]);
            foreach (var point in points.Where(p => p.Count >= LeastPlaces))
            {
                var source = new SourcePoint(point);
                foreach (var place in point)
                    pointOf[place] = source;
            }
        }
    }

    /// <returns>null = it is a usual place</returns>
    public SourcePoint? Of(SeenPlace place) => pointOf.GetValueOrDefault(place);
}
