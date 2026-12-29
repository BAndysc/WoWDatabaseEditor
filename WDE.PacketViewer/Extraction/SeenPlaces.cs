using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using WDE.PacketViewer.Extraction.Movement;

namespace WDE.PacketViewer.Extraction;

/// <summary>Where the creatures and objects without a spawn in the database were seen.</summary>
public static class SeenPlaces
{
    /// <summary>The places of the sniffed objects without a spawn, in the order they were seen.</summary>
    public static List<SeenPlace> Find(SniffExtractionContext context, CancellationToken token)
    {
        var places = new List<SeenPlace>();
        var ofEntry = new Dictionary<(bool isGameObject, uint entry, int map), List<SeenPlace>>();
        foreach (var item in context.Creatures.Concat(context.GameObjects))
        {
            token.ThrowIfCancellationRequested();
            if (item.DatabaseGuid.HasValue || item.IsSummon || item.IsPassenger || !item.WasAlreadyThere || item.Position is not { } position)
                continue;
            if (!ofEntry.TryGetValue((item.IsGameObject, item.Entry, item.Map), out var others))
                others = ofEntry[(item.IsGameObject, item.Entry, item.Map)] = [];
            // a respawn, or the same unit seen again with another guid
            if (SamePlace(others, item, position, context.WanderDistances.CanBeAway(item) > 0) is { } same)
            {
                same.Units.Add(item);
                continue;
            }
            var place = new SeenPlace(position, [item]) { IsTwin = others.Any(o => Vector3.Distance(o.Position, position) <= SpawnDoubts.SameSpot) };
            others.Add(place);
            places.Add(place);
        }
        return places;
    }

    /// <summary>The closest place whose creature this one can be. The ones of a pack stand close together, but they are
    /// there at the same time. One which wanders can come back anywhere where the other one walked.</summary>
    public static SeenPlace? SamePlace(List<SeenPlace> places, SniffedObject item, Vector3 position, bool wanders = false)
    {
        SeenPlace? best = null;
        var bestDistance = SniffExtractionContext.MatchDistance;
        foreach (var place in places)
        {
            var distance = Vector3.Distance(place.Position, position);
            if (wanders)
                foreach (var track in place.Units.SelectMany(u => u.Tracks))
                    distance = Math.Min(distance, PatrolPathFinder.DistanceTo(track.Points, position));
            if (distance > bestDistance || place.Units.Any(u => SniffExtractionContext.Overlap(u, item)))
                continue;
            best = place;
            bestDistance = distance;
        }
        return best;
    }
}
