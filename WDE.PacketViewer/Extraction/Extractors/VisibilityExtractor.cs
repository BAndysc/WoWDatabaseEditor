using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using WDE.Common.Database;
using WDE.Module.Attributes;
using WDE.PacketViewer.Extraction.Movement;
using WDE.PacketViewer.Mcp.SniffEvents;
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
    // what comes into range is seen a bit inside of its range, never outside of it
    private const float LargeRange = 205, GiganticRange = 410;
    // a few sightings can be a chance (the server moved the player and told of all around its new place)
    private const int FewestSightings = 3;
    private const int SightingsToBeSure = 8;
    /// <summary>Each one is a query.</summary>
    private const int MostSpawnsToLook = 50;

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

        var ofMaps = RangesOf(context.Sniffs);
        var telling = context.Creatures.SelectMany(c => c.Sightings).Where(s => s.Info.ToldVisibility != null).Select(s => s.Sniff).ToHashSet();
        foreach (var creatures in context.Creatures.Where(c => !c.IsPassenger).GroupBy(c => c.Entry))
        {
            token.ThrowIfCancellationRequested();
            var seen = SightingsOf(creatures.SelectMany(c => c.Sightings).Where(s => !telling.Contains(s.Sniff)), ofMaps);
            var told = creatures.SelectMany(c => c.Sightings).Select(s => s.Info.ToldVisibility).FirstOrDefault(v => v != null);
            if ((told ?? seen?.Distance) is not { } distance)
                continue;
            var current = await database.GetCreatureTemplateAddon(creatures.Key);
            if (!IsEnough(current, distance) || context.IncludeExisting)
                result.Add(Suggest([.. creatures], distance, seen, told != null, current, await FindOwnRows(context.CreatureSpawns.GetValueOrDefault(creatures.Key) ?? [])));
        }
    }

    /// <summary>The rows of single spawns, for which the one of the entry does not count.</summary>
    /// <returns>null = there are too many spawns to look</returns>
    private async Task<IReadOnlyList<ICreatureAddon>?> FindOwnRows(IReadOnlyList<ICreature> spawns)
    {
        if (spawns.Count > MostSpawnsToLook)
            return null;
        var rows = new List<ICreatureAddon>();
        foreach (var spawn in spawns)
            if (await database.GetCreatureAddon(spawn.Entry, spawn.Guid) is { } row)
                rows.Add(row);
        return rows;
    }

    /// <summary>How far the player sees on each map, from all the sniffs together.</summary>
    private static Dictionary<int, SniffVisibility> RangesOf(IReadOnlyList<SniffEventCollector> sniffs)
    {
        var ofMaps = new Dictionary<int, SniffVisibility>();
        foreach (var (map, seen) in sniffs.SelectMany(s => s.VisibilityOfMaps))
        {
            if (!ofMaps.TryGetValue(map, out var all))
                ofMaps[map] = all = new SniffVisibility();
            all.Add(seen);
        }
        return ofMaps;
    }

    /// <summary>The creatures of an entry came into sight from far away.</summary>
    /// <param name="Usual">in yards</param>
    /// <param name="Far">how many times from further away than the rest</param>
    /// <param name="All">how many times they came into sight</param>
    private readonly record struct FarSightings(float Usual, int Far, int All)
    {
        public VisibilityDistance Distance => Usual <= LargeRange ? VisibilityDistance.Large : Usual <= GiganticRange ? VisibilityDistance.Gigantic : VisibilityDistance.Infinite;
    }

    /// <param name="creatures">in the sniffs whose servers don't tell the distance: where they do, the ones without it have the usual one</param>
    /// <param name="ofMaps">how far the player sees</param>
    /// <returns>null = not seen from far away most of the times</returns>
    private static FarSightings? SightingsOf(IEnumerable<Sighting> creatures, IReadOnlyDictionary<int, SniffVisibility> ofMaps)
    {
        var sightings = creatures.SelectMany(s => s.Info.SeenFrom ?? []).Where(s => ofMaps.TryGetValue(s.Map, out var ofMap) && ofMap.Range > 0).ToList();
        var far = sightings.Where(s => ofMaps[s.Map].IsFar(s.Distance)).Select(s => s.Distance).Order().ToList();
        return far.Count < FewestSightings || far.Count * 2 < sightings.Count ? null : new FarSightings(far[far.Count / 2], far.Count, sightings.Count);
    }

    /// <summary>(seen from 180 yards says nothing against a range which is longer than that)</summary>
    private static bool IsEnough(IBaseCreatureAddon? current, VisibilityDistance seen) => Reach(DistanceOf(current)) >= Reach(seen);

    private static VisibilityDistance DistanceOf(IBaseCreatureAddon? addon) => (VisibilityDistance)(addon?.VisibilityDistanceType ?? 0);

    /// <param name="units">of the entry</param>
    /// <param name="sniffed">what it should have</param>
    /// <param name="seen">null = the player did not see it from far away</param>
    /// <param name="isTold">by the server, the distance is no guess then</param>
    /// <param name="template">of the database</param>
    /// <param name="ownRows">of the spawns, null = not known</param>
    private SniffCandidate Suggest(IReadOnlyList<SniffedObject> units, VisibilityDistance sniffed, FarSightings? seen, bool isTold, ICreatureTemplateAddon? template, IReadOnlyList<ICreatureAddon>? ownRows)
    {
        var (unit, current) = (units[0], DistanceOf(template));
        bool isEnough = IsEnough(template, sniffed);
        var notes = new List<string>();
        if (isTold)
            notes.Add($"The server of the sniff says it: {Name(sniffed)}");
        if (seen is { } far)
            notes.Add($"Came into the range of the player from {far.Usual:0} yards, {far.Far} of {far.All} times from further away than the rest");
        notes.Add($"The database has {Name(current)}");
        List<ICreatureAddon> shorter = isEnough ? [] : [.. (ownRows ?? []).Where(row => !IsEnough(row, sniffed))];
        if (shorter.Count > 0)
            notes.Add($"{shorter.Count} spawn(s) have a creature_addon row of their own, which counts instead of the one of the entry: they get it, too");
        else if (!isEnough && ownRows == null)
            notes.Add("Spawns with a creature_addon row of their own keep what that row says");
        if (sniffed == VisibilityDistance.Infinite && !isTold)
            notes.Add("Further than any range of the cores: it may also be shown by a script, or be part of a scene");
        var update = new CreatureAddonUpdate
        {
            Key = unit.Entry, IsTemplate = true, RowExists = template != null, Current = template,
            VisibilityDistanceType = (uint)sniffed, Comment = $"{unit.Name} ({unit.Entry})"
        };
        return new SniffCandidate
        {
            Id = $"visibility:entry:{unit.Entry}", Kind = Kind, Entry = unit.Entry, IsOnlyOfLooks = true,
            SniffGuids = units.Select(u => u.GuidString).Take(SniffCandidate.MaxGuids).ToList(),
            Packets = units.Select(u => u.First.FirstPacket).Order().Take(SniffCandidate.MaxPackets).ToList(), Notes = notes,
            Confidence = isTold ? ExtractionConfidence.High : sniffed == VisibilityDistance.Infinite ? ExtractionConfidence.Low : seen?.Far >= SightingsToBeSure ? ExtractionConfidence.High : ExtractionConfidence.Medium,
            Title = $"{unit.Name} ({unit.Entry}): {(isTold ? "" : $"seen from {seen?.Usual:0} yards, ")}visibility distance {Name(sniffed)}",
            Details = new { seenFrom = seen?.Usual is { } yards ? MathF.Round(yards) : (float?)null, farSightings = seen?.Far, sightings = seen?.All, visibilityDistanceType = (uint)sniffed, current = (uint)current },
            // nothing to change where the database lets it be seen from as far already, or further
            CreateQuery = isEnough ? null : _ => Task.FromResult(QueryOf(update, shorter))
        };
    }

    /// <param name="ofEntry">for the row of the entry</param>
    /// <param name="ownRows">rows of spawns which get the same</param>
    private IQuery? QueryOf(CreatureAddonUpdate ofEntry, IReadOnlyList<ICreatureAddon> ownRows)
    {
        if (ownRows.Count == 0 || addons.TryUpdate(ofEntry) is not { } first)
            return addons.TryUpdate(ofEntry);
        var query = Queries.BeginTransaction(DataDatabaseType.World);
        query.Add(first);
        foreach (var row in ownRows)
            if (addons.TryUpdate(new CreatureAddonUpdate { Key = row.Guid, IsTemplate = false, RowExists = true, Current = row, VisibilityDistanceType = ofEntry.VisibilityDistanceType, Comment = ofEntry.Comment }) is { } ofSpawn)
                query.Add(ofSpawn);
        return query.Close();
    }

    /// <summary>How far each of the ranges reaches, to tell which of two is the longer one.</summary>
    private static int Reach(VisibilityDistance distance) => distance switch
    {
        VisibilityDistance.Tiny => 25, VisibilityDistance.Small => 50, VisibilityDistance.Normal => 100,
        VisibilityDistance.Large => 200, VisibilityDistance.Gigantic => 400, _ => 533
    };

    private static string Name(VisibilityDistance distance) => distance == VisibilityDistance.Infinite ? "infinite" : $"{distance.ToString().ToLowerInvariant()} ({Reach(distance)} yd)";
}
