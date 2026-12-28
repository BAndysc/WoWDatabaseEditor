using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using WDE.Common.Database;
using WDE.Module.Attributes;
using WDE.PacketViewer.Extraction.Movement;
using WDE.PacketViewer.Processing.Processors.Utils;
using WDE.QueryGenerators.Base;
using WDE.QueryGenerators.Models;
using WDE.SqlQueryGenerator;

namespace WDE.PacketViewer.Extraction.Extractors;

/// <summary>Creatures which the player of the sniffs saw from further away than the rest: the server tells of
/// somebody when they come into the range of the player, and how far away they are then is how far they are seen
/// (<see cref="SniffVisibility"/>).</summary>
[AutoRegister]
[SingleInstance]
public class VisibilityExtractor : ISniffCandidateExtractor
{
    // the ranges which the cores know, as the column of the database names them
    private const uint Normal = 0, Tiny = 1, Small = 2, Large = 3, Gigantic = 4, Infinite = 5;
    // what comes into range is seen a bit inside of its range, never outside of it
    private const float LargeRange = 205, GiganticRange = 410;
    // a few sightings can be a chance (the server moved the player and told of all around its new place)
    private const int FewestSightings = 3;
    private const int SightingsToBeSure = 8;

    private readonly ICachedDatabaseProvider database;
    private readonly IQueryGenerator<CreatureAddonUpdate> addons;
    private readonly bool hasColumn;

    public VisibilityExtractor(ICachedDatabaseProvider database, IQueryGenerator<CreatureAddonUpdate> addons,
        IEnumerable<ICreatureAddonSchemaInfoProvider> schema)
    {
        this.database = database;
        this.addons = addons;
        hasColumn = schema.Any(s => (s.Columns & CreatureAddonColumns.VisibilityDistance) != 0);
    }

    public string Kind => "visibility";
    public string Description => "Creatures seen from further away than the visibility distance of the database lets them be seen";

    public async Task Extract(SniffExtractionContext context, List<SniffCandidate> result, CancellationToken token)
    {
        if (!hasColumn)
            return;

        // how far the player sees on each map, from all the sniffs together
        var ofMaps = new Dictionary<int, SniffVisibility>();
        foreach (var sniff in context.Sniffs)
        {
            foreach (var (map, seen) in sniff.VisibilityOfMaps)
            {
                if (!ofMaps.TryGetValue(map, out var all))
                    ofMaps[map] = all = new SniffVisibility();
                all.Add(seen);
            }
        }

        foreach (var entryGroup in context.Creatures.Where(c => !c.IsPassenger).GroupBy(c => c.Entry))
        {
            token.ThrowIfCancellationRequested();
            var units = entryGroup.ToList();
            var sightings = units.SelectMany(u => u.Sightings).Where(s => s.Info.SeenFrom != null).SelectMany(s => s.Info.SeenFrom!)
                .Where(s => ofMaps.TryGetValue(s.Map, out var ofMap) && ofMap.Range > 0).ToList();
            var far = sightings.Where(s => ofMaps[s.Map].IsFar(s.Distance)).Select(s => s.Distance).Order().ToList();
            // seen from far away most of the times it came into range
            if (far.Count < FewestSightings || far.Count * 2 < sightings.Count)
                continue;

            float usual = far[far.Count / 2];
            uint sniffed = usual <= LargeRange ? Large : usual <= GiganticRange ? Gigantic : Infinite;
            var entry = entryGroup.Key;
            var template = await database.GetCreatureTemplateAddon(entry);
            uint current = template?.VisibilityDistanceType ?? Normal;
            // (seen from 180 yards says nothing against a range which is longer than that)
            bool hasAlready = Reach(current) >= Reach(sniffed);
            if (hasAlready && !context.IncludeExisting)
                continue;

            var unit = units[0];
            var notes = new List<string>
            {
                $"Came into the range of the player from {usual:0} yards, {far.Count} of {sightings.Count} times from further away than the rest",
                $"The database has {Name(current)}"
            };
            if (!hasAlready)
                notes.Add("Spawns with a creature_addon row of their own keep what that row says");
            if (sniffed == Infinite)
                notes.Add("Further than any range of the cores: it may also be shown by a script, or be part of a scene");
            var update = new CreatureAddonUpdate
            {
                Key = entry, IsTemplate = true, RowExists = template != null, Current = template,
                VisibilityDistanceType = sniffed, Comment = $"{unit.Name} ({entry})"
            };
            result.Add(new SniffCandidate
            {
                Id = $"visibility:entry:{entry}", Kind = Kind, Entry = entry,
                SniffGuids = units.Select(u => u.GuidString).Take(SniffCandidate.MaxGuids).ToList(),
                Packets = units.Select(u => u.First.FirstPacket).Order().Take(SniffCandidate.MaxPackets).ToList(), Notes = notes,
                Confidence = sniffed == Infinite ? ExtractionConfidence.Low
                    : far.Count >= SightingsToBeSure ? ExtractionConfidence.High : ExtractionConfidence.Medium,
                Title = $"{unit.Name} ({entry}): seen from {usual:0} yards, visibility distance {Name(sniffed)}",
                Details = new { seenFrom = MathF.Round(usual), farSightings = far.Count, sightings = sightings.Count, visibilityDistanceType = sniffed, current },
                // nothing to change where the database lets it be seen from as far already, or further
                CreateQuery = hasAlready ? null : _ => Task.FromResult<IQuery?>(addons.TryUpdate(update))
            });
        }
    }

    // how far each of the ranges reaches, to tell which of two is the longer one
    private static int Reach(uint type) => type switch
    {
        Tiny => 25, Small => 50, Normal => 100, Large => 200, Gigantic => 400, _ => 533
    };

    private static string Name(uint type) => type switch
    {
        Tiny => "tiny (25 yd)", Small => "small (50 yd)", Normal => "normal (100 yd)", Large => "large (200 yd)",
        Gigantic => "gigantic (400 yd)", _ => "infinite"
    };
}
