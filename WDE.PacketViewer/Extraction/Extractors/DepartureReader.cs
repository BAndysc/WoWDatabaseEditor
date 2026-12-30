using System.Collections.Generic;
using System.Linq;
using System.Threading;
using WDE.Common.Database;
using WDE.Common.Services;
using WDE.PacketViewer.Extraction.Movement;
using WDE.PacketViewer.Extraction.Verification;
using WDE.PacketViewer.Mcp.SniffEvents;

namespace WDE.PacketViewer.Extraction.Extractors;

/// <summary>Creatures without a script which run or fly away and are gone at the end, e.g. prisoners which were set free: scenes without a word, and no patrols.</summary>
internal sealed class DepartureReader(ICachedDatabaseProvider database, IDbcSpellService spells)
{
    /// <summary>One can have been removed by anything.</summary>
    private const int Fewest = 2, Many = 4;
    /// <summary>In percent of the ones which were seen going, alive.</summary>
    private const int MostOfThem = 50;
    /// <summary>In yards: a shared end.</summary>
    private const float SameEnd = 8;

    private readonly record struct Seen(int Sniff, Departure Departure);

    /// <param name="context">the sniffs</param>
    /// <param name="scenes">with lines, they have what their speakers do</param>
    /// <param name="token">to stop</param>
    public IEnumerable<SniffCandidate> Find(SniffExtractionContext context, IReadOnlyList<SeenScene> scenes, CancellationToken token)
    {
        var speakers = scenes.SelectMany(s => s.Actors).ToHashSet();
        foreach (var group in context.Creatures.Where(c => !c.IsPassenger).GroupBy(c => c.Entry))
        {
            token.ThrowIfCancellationRequested();
            var leaving = group.Where(Visitors.Left).ToList();
            if (leaving.Count < Fewest || database.GetCachedCreatureTemplate(group.Key) is not { } template || context.ScriptsOf(template) != null || context.HasNothingToScript(group.Key) || context.HitScenes.Of(group.Key) != null)
                continue;
            var seen = new List<Seen>();
            foreach (var unit in leaving)
            {
                var sighting = unit.Sightings[^1];
                if (Departure.Find([.. context.Sniffs[sighting.Sniff].EventsByGuid[sighting.Info.Guid]]) is { } departure)
                    seen.Add(new Seen(sighting.Sniff, departure));
            }
            if (seen.Count < Fewest || !Amounts.IsAtLeast(seen.Count, leaving.Count, MostOfThem) || seen.TrueForAll(s => speakers.Contains(s.Departure.Guid)))
                continue;
            yield return Suggest(template, seen, leaving.Count, group.Any(c => c.DatabaseCreature != null));
        }
    }

    private SniffCandidate Suggest(ICreatureTemplate template, List<Seen> seen, int leaving, bool hasSpawns)
    {
        // the one of which the most was seen
        var (sniff, best) = seen.OrderByDescending(s => s.Departure.IsFromSpawn).ThenByDescending(s => s.Departure.Yards).First();
        var ends = new List<ScenePosition>();
        var goesAnywhere = best.Relative != null && seen.TrueForAll(s => s.Departure.Relative == best.Relative);
        foreach (var (_, departure) in goesAnywhere ? seen.Take(1) : seen)
            if (!ends.Exists(e => e.DistanceTo(departure.End) <= SameEnd))
                ends.Add(departure.End);
        var notes = new List<string> { $"{seen.Count} of {leaving} which went away alive did it at the end of a way. A patrol path would bring them back again and again: a script has to send them once and remove them" };
        if (ends.Count > 1)
            notes.Add($"They go to {ends.Count} different places, the scene is the one of {best.Guid}: draft each way on its own, and let what starts it choose the right one");
        if (best.IsFromSpawn)
            notes.Add(hasSpawns ? "It sets off right after its spawn" : "It sets off right after its spawn, and the database has no spawn of it: what summons it is a part of the scene");
        return new SniffCandidate
        {
            Id = $"{SceneExtractor.KindName}:{template.Entry}:away", Kind = SceneExtractor.KindName, Entry = template.Entry, SniffGuids = [best.Guid, .. seen.Select(s => s.Departure.Guid).Where(g => g != best.Guid).Take(SniffCandidate.MaxGuids - 1)],
            Packets = [best.FromPacket, best.ToPacket], Scene = new SniffSceneRange(sniff, best.FromPacket, best.ToPacket, [best.Guid]),
            Confidence = seen.Count >= Many && ends.Count == 1 ? ExtractionConfidence.High : seen.Count >= Many || ends.Count == 1 ? ExtractionConfidence.Medium : ExtractionConfidence.Low,
            Title = $"{template.Name} ({template.Entry}): goes {(goesAnywhere ? best.Relative.ToString() : $"{best.Yards:0} yd away")}{(best.SpellsAtEnd.Count > 0 ? $", casts {best.SpellsAtEnd.First(ShownItems.InTitle, spells.Named)}" : "")} and is gone, {seen.Count} of {leaving} times",
            Notes = notes, Details = new { sniff, fromPacket = best.FromPacket, toPacket = best.ToPacket, actors = new[] { best.Guid }, places = ends.Count }
        };
    }
}
