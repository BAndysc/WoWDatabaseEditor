using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using WDE.Common.Database;
using WDE.PacketViewer.Extraction.Formations;
using WDE.PacketViewer.Extraction.Movement;
using WDE.PacketViewer.Mcp.SniffEvents;

namespace WDE.PacketViewer.Extraction;

/// <summary>Gives creatures without a spawn the one on whose path they were: a patrol can be seen far from its spawn, and never come there.</summary>
/// <param name="context">of the sniffs</param>
/// <param name="paths">of the database</param>
/// <param name="formations">of the database</param>
internal sealed class PatrolsOnTheirWay(SniffExtractionContext context, SpawnPaths paths, SpawnFormations formations)
{
    /// <summary>In yards: the way of the server is a bit rounder than the points.</summary>
    private const float OnPath = 2;
    /// <summary>In yards: a single place on a path can be chance.</summary>
    private const float ExactlyOnPath = 0.5f;
    /// <summary>In yards: no path goes so far away from its spawn.</summary>
    private const float Farthest = 800;
    /// <summary>In percent: a fight can take it away from its path.</summary>
    private const int MostPlaces = 90;
    /// <summary>Who stands so long is no patrol.</summary>
    private const int StandsSeconds = 60;

    private readonly record struct Pair(SniffedObject Walker, ICreature Spawn, float Yards);

    public async Task Assign(CancellationToken token)
    {
        var owners = context.Creatures.Where(c => c.DatabaseCreature != null).GroupBy(c => c.DatabaseCreature!.Guid).ToDictionary(c => c.Key, c => c.ToList());
        foreach (var ofEntry in context.Creatures.Where(CanBeUnderWay).GroupBy(c => c.Entry))
        {
            token.ThrowIfCancellationRequested();
            var pairs = new List<Pair>();
            var walkers = ofEntry.Select(c => (Unit: c, Places: PlacesOf(c))).ToList();
            foreach (var spawn in context.CreatureSpawns[ofEntry.Key].Where(s => s.MovementType.HasPath()))
            {
                var home = new Vector3(spawn.X, spawn.Y, spawn.Z);
                var near = walkers.Where(w => w.Unit.Map == spawn.Map && w.Unit.CanBeIn(spawn.PhaseId) && Vector3.Distance(w.Places[0], home) <= Farthest).ToList();
                if (near.Count == 0 || await paths.Of(spawn, formations, context.Addons) is not { Points.Count: > 1 } path)
                    continue;
                var points = path.Points.Select(p => p.Position).ToList();
                pairs.AddRange(near.Select(w => (w.Unit, Yards: YardsFrom(w.Places, points))).Where(w => w.Yards != null).Select(w => new Pair(w.Unit, spawn, w.Yards!.Value)));
            }
            foreach (var (walker, spawn, _) in pairs.OrderBy(p => p.Yards))
            {
                if (walker.DatabaseCreature != null)
                    continue;
                if (!owners.TryGetValue(spawn.Guid, out var known))
                    known = owners[spawn.Guid] = [];
                if (known.Exists(other => SniffExtractionContext.Overlap(other, walker)))
                    continue;
                known.Add(walker);
                walker.DatabaseCreature = spawn;
            }
        }
    }

    /// <summary>(Who appeared in sight did so at its home, and that one is compared already.)</summary>
    private bool CanBeUnderWay(SniffedObject creature) =>
        creature is { DatabaseCreature: null, IsSummon: false, IsPassenger: false, Position: { } place } && !creature.Sightings.Exists(s => s.Info.Spawned)
        && (creature.Moves > 0 || creature.First.WasDeadAtFirst || ShortStops.SecondsInSight(context.Sniffs, new SeenPlace(place, [creature])) < StandsSeconds);

    private static List<Vector3> PlacesOf(SniffedObject creature) =>
        [.. creature.Sightings.Select(s => s.Info.FirstPosition).OfType<float[]>().Select(p => new Vector3(p[0], p[1], p[2])), .. creature.Tracks.SelectMany(t => t.Points).Select(p => p.Position)];

    /// <param name="places">where a creature was</param>
    /// <param name="path">the points of the database</param>
    /// <returns>the most which it was beside the path, null = it does not walk there</returns>
    internal static float? YardsFrom(IReadOnlyList<Vector3> places, IReadOnlyList<Vector3> path)
    {
        // (at the end it goes back to the first point)
        List<TrackPoint> all = [.. path.Append(path[0]).Select(p => new TrackPoint(p))];
        var yards = places.Select(p => PatrolPathFinder.DistanceTo(all, p)).Order().ToList();
        var limit = places.Distinct().Skip(1).Any() ? OnPath : ExactlyOnPath;
        return Amounts.IsAtLeast(yards.Count(y => y <= limit), yards.Count, MostPlaces) ? yards.Last(y => y <= limit) : null;
    }
}
