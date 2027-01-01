using System.Collections.Generic;
using System.Linq;
using WDE.PacketViewer.Extraction.Movement;

namespace WDE.PacketViewer.Extraction.Drafts;

/// <summary>A stop with the points of the path where it is made.</summary>
/// <param name="Visits">the numbers of the points, in the order in which the creature comes there. It comes there more than once when the path does</param>
/// <param name="Stop">what the creature does there</param>
public sealed record StopOnPath(IReadOnlyList<PointsOfVisit> Visits, PathStop Stop)
{
    /// <summary>All of them.</summary>
    public IReadOnlyList<uint> Points => [.. Visits.SelectMany(v => v.Points)];

    /// <param name="path">all of its points</param>
    /// <param name="points">the ones at the place of the stop</param>
    /// <param name="stop">what the creature does there</param>
    public static StopOnPath Of(SpawnPath path, IReadOnlyList<SpawnPathPoint> points, PathStop stop)
    {
        var there = points.Select(p => p.Id).ToHashSet();
        var visits = new List<List<uint>>();
        var stays = false;
        foreach (var point in path.Points.Select(p => p.Id))
        {
            if (!there.Contains(point))
                stays = false;
            else if (stays)
                visits[^1].Add(point);
            else
            {
                visits.Add([point]);
                stays = true;
            }
        }
        // (after the last point it goes to the first one)
        if (stays && visits.Count > 1 && visits[0][0] == path.Points[0].Id)
        {
            visits[^1].AddRange(visits[0]);
            visits.RemoveAt(0);
        }
        return new StopOnPath([.. visits.Select(v => new PointsOfVisit(v))], stop);
    }
}

/// <param name="Points">one after another at the same place, at least one. What it does there begins at the first one</param>
public readonly record struct PointsOfVisit(IReadOnlyList<uint> Points)
{
    public uint First => Points[0];
}

/// <summary>A path of the database with the stops where something is done.</summary>
/// <param name="Path">which the creature walks on its own</param>
/// <param name="Stops">without a script yet</param>
/// <param name="Spawn">the guid of the one who walks it</param>
public sealed record PathWithStops(SpawnPath Path, IReadOnlyList<StopOnPath> Stops, uint Spawn);
