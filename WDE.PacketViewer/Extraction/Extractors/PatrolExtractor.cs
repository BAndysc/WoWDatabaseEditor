using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using WDE.Common.CoreVersion;
using WDE.Common.Database;
using WDE.Common.Services;
using WDE.Module.Attributes;
using WDE.PacketViewer.Extraction.Movement;
using WDE.QueryGenerators.Base;
using WDE.QueryGenerators.Models;
using WDE.SqlQueryGenerator;

namespace WDE.PacketViewer.Extraction.Extractors;

/// <summary>The paths of patrolling spawns, for spawns which have none.</summary>
[AutoRegister]
[SingleInstance]
public class PatrolExtractor : ISniffCandidateExtractor
{
    public const float RandomMovementRatio = 0.65f;
    /// <summary>Creatures walk with 2.5 yd/s and run with 7 by default.</summary>
    private const float RunSpeed = 4.5f;
    /// <summary>creature_movement: the unit keeps its direction.</summary>
    private const float MangosNoOrientation = 100;

    private readonly ICachedDatabaseProvider database;
    private readonly IReadOnlyList<ICreaturePathAttachmentProvider> attachments;
    private readonly IWaypointSchemaInfoProvider? schema;
    private readonly IQueryGenerator<IWaypointData> waypointData;
    private readonly IQueryGenerator<IMangosCreatureMovement> mangosMovement;
    private readonly IQueryGenerator<IMangosCreatureMovementTemplate> mangosTemplate;
    private readonly IQueryGenerator<IWaypointPathHeader> pathHeader;
    private readonly IQueryGenerator<CreatureAddonUpdate> addons;
    private readonly SpawnPaths paths;
    private readonly IDbcSpellService spells;

    public PatrolExtractor(ICachedDatabaseProvider database,
        IEnumerable<ICreaturePathAttachmentProvider> attachments,
        IEnumerable<IWaypointSchemaInfoProvider> schemas,
        IQueryGenerator<IWaypointData> waypointData,
        IQueryGenerator<IMangosCreatureMovement> mangosMovement,
        IQueryGenerator<IMangosCreatureMovementTemplate> mangosTemplate,
        IQueryGenerator<IWaypointPathHeader> pathHeader,
        IQueryGenerator<CreatureAddonUpdate> addons,
        IDbcSpellService spells)
    {
        this.spells = spells;
        this.database = database;
        this.attachments = attachments.ToList();
        paths = new SpawnPaths(database, this.attachments);
        schema = schemas.FirstOrDefault();
        this.waypointData = waypointData;
        this.mangosMovement = mangosMovement;
        this.mangosTemplate = mangosTemplate;
        this.pathHeader = pathHeader;
        this.addons = addons;
    }

    public string Kind => "patrol";
    public string Description => "Waypoint paths of patrolling creatures (loops, back and forth, or the part which was seen)";

    public async Task Extract(SniffExtractionContext context, List<SniffCandidate> result, CancellationToken token)
    {
        var walkers = context.Creatures.Where(c => !c.IsSummon && c.WasAlreadyThere && c.Tracks.Count > 0 && c.RandomRatio <= RandomMovementRatio);
        var stops = new PathStopReader(context.Sniffs, spells);
        var withoutSpawn = new Dictionary<uint, List<Walker>>();
        foreach (var group in walkers.GroupBy(c => c.DatabaseGuid is { } guid ? "db" + guid : c.GuidString))
        {
            token.ThrowIfCancellationRequested();
            var units = group.ToList();
            if (PatrolPathFinder.Find(units.SelectMany(u => u.Tracks).ToList()) is not { } path)
                continue;

            var walker = new Walker(units, path);
            if (walker.Unit.DatabaseCreature is { } spawn)
            {
                if (await OfSpawn(context, walker, spawn, stops) is { } candidate)
                    result.Add(candidate);
            }
            else if (context.OnlyEntry.HasValue)
                result.Add(WithoutSpawn(walker));
            else if (withoutSpawn.TryGetValue(walker.Unit.Entry, out var others))
                others.Add(walker);
            else
                withoutSpawn[walker.Unit.Entry] = [walker];
        }
        result.AddRange(withoutSpawn.Values.Select(WithoutSpawns));
    }

    /// <returns>null = the spawn has a path already</returns>
    private async Task<SniffCandidate?> OfSpawn(SniffExtractionContext context, Walker walker, ICreature spawn, PathStopReader stops)
    {
        var (unit, path) = (walker.Unit, walker.Path);
        var existing = (await paths.Of(spawn))?.Points;
        if (existing is { Count: > 1 } && !context.IncludeExisting)
            return null;

        var points = PatrolPathFinder.StartAt(path, new Vector3(spawn.X, spawn.Y, spawn.Z));
        var ofEntry = await IsPathOfEntry(context, spawn);
        var notes = NotesOf(walker, points, existing, stops);
        if (ofEntry)
            notes.Add("The entry has a single spawn: the path is added to the entry");

        return new SniffCandidate
        {
            Id = $"patrol:{spawn.Guid}", Kind = Kind, Entry = unit.Entry, DatabaseGuid = spawn.Guid, SniffGuids = walker.Guids, Packets = walker.Packets,
            Notes = notes, Confidence = path.Confidence, Details = Details(path, points),
            Title = $"{walker.Name}: {ShapeName(path.Shape)} path, {points.Count} points, {path.Length:0} yd",
            CreateQuery = _ => CreateQuery(spawn, points, path.Speed > RunSpeed, unit.Name, ofEntry),
            Preview = new SniffPreview.Path(spawn.Map, spawn.Entry, spawn.Guid, ofEntry, Comment(unit.Name, spawn, ofEntry),
                points.Select((p, i) => new Point(0, (uint)i + 1, p, path.Speed > RunSpeed).ToUniversal()).ToList())
        };
    }

    /// <param name="walker">with a spawn in the database</param>
    /// <param name="points">the new path</param>
    /// <param name="existing">the path in the database, null = none</param>
    /// <param name="stops">tells what it does on the way</param>
    private static List<string> NotesOf(Walker walker, List<TrackPoint> points, IReadOnlyList<SpawnPathPoint>? existing, PathStopReader stops)
    {
        var path = walker.Path;
        var notes = new List<string> { path.Reason };
        if (existing is { Count: > 1 })
            notes.Add($"The spawn has a path of {existing.Count} points already, applying replaces it. The new points are up to " +
                      $"{points.Max(p => PatrolPathFinder.DistanceTo(existing.Select(e => new TrackPoint(e.Position)).ToList(), p.Position)):0.#} yd from it");
        if (path.Shape == PatrolShape.Partial)
            notes.Add("The end of the path was not seen: the creature would walk straight from the last point to the first one");
        if (path.Speed > RunSpeed)
            notes.Add($"It runs ({path.Speed:0.#} yd/s)");
        if (walker.Unit.AlternativeSpawns.Count > 0)
            notes.Add($"Other spawns of the entry at the same place: {string.Join(", ", walker.Unit.AlternativeSpawns)}");

        if (existing is not { Count: > 1 })
        {
            if (stops.Read(walker.Units) is { Count: > 0 } busy)
                notes.Add($"It does something at {busy.Count} of its stops: add the path, then look for the scripts of its points (kind '{PathScriptExtractor.KindName}')");
        }
        else if (existing.Any(p => p.HasScript))
            notes.Add("Points of the path in the database start scripts: the new points have none, set them again");
        return notes;
    }

    private SniffCandidate WithoutSpawn(Walker walker) => new()
    {
        Id = $"patrol:{walker.Unit.GuidString}", Kind = Kind, Entry = walker.Unit.Entry, SniffGuids = walker.Guids, Packets = walker.Packets,
        Notes = [walker.Path.Reason, "The creature has no spawn in the database: add the spawn first (kind 'spawn')"],
        Title = $"{walker.Name}: a path, but no spawn", Confidence = ExtractionConfidence.Low, Details = Details(walker.Path, walker.Path.Points)
    };

    /// <summary>One line per entry: a walker without a spawn has nothing to apply yet.</summary>
    private SniffCandidate WithoutSpawns(List<Walker> walkers) => new()
    {
        Id = $"patrol:entry{walkers[0].Unit.Entry}", Kind = Kind, Entry = walkers[0].Unit.Entry, Confidence = ExtractionConfidence.Low,
        SniffGuids = walkers.Select(w => w.Unit.GuidString).Take(SniffCandidate.MaxGuids).ToList(), Packets = walkers.SelectMany(w => w.Packets).Order().Take(SniffCandidate.MaxPackets).ToList(),
        Title = $"{walkers[0].Name}: {(walkers.Count == 1 ? "a path" : $"{walkers.Count} paths")}, but no spawn",
        Notes =
        [
            "The creatures have no spawn in the database: add the spawns first (kind 'spawn'), then look for the paths again",
            "The points of the paths are listed when only this entry is asked for"
        ],
        Details = walkers.Take(SniffCandidate.MaxGuids).Select(w => new
        {
            guid = w.Unit.GuidString, shape = w.Path.Shape.ToString(), length = w.Path.Length, points = w.Path.Points.Count
        }).ToList()
    };

    /// <summary>A creature with the path which it walked.</summary>
    /// <param name="units">the same creature, once for each time it was in sight</param>
    /// <param name="path">of all of them</param>
    private sealed class Walker(List<SniffedObject> units, PatrolPath path)
    {
        public List<SniffedObject> Units => units;
        public SniffedObject Unit => units[0];
        public PatrolPath Path => path;
        public string Name { get; } = $"{units[0].Name ?? "creature"} ({units[0].Entry})";
        public List<string> Guids { get; } = units.Select(u => u.GuidString).ToList();
        public List<int> Packets { get; } = units.SelectMany(u => u.Tracks).Select(t => t.FirstPacket).Order().Take(SniffCandidate.MaxPackets).ToList();
    }

    private static string ShapeName(PatrolShape shape) => shape switch
    {
        PatrolShape.BackAndForth => "back and forth",
        PatrolShape.Partial => "a part of a",
        _ => "loop"
    };

    private static object Details(PatrolPath path, List<TrackPoint> points) => new
    {
        shape = path.Shape.ToString(),
        length = path.Length,
        speed = path.Speed,
        points = points.Select(p => new { x = p.Position.X, y = p.Position.Y, z = p.Position.Z, waitMs = p.WaitMs is > 0 ? p.WaitMs : null, o = p.Orientation }).ToList()
    };

    /// <summary>The path belongs to the entry when it has a single spawn, and that spawn has no path or addon of its own
    /// (it would be used instead).</summary>
    private async Task<bool> IsPathOfEntry(SniffExtractionContext context, ICreature spawn)
    {
        if (attachments.Count == 0 || context.CreatureSpawns[spawn.Entry].Count != 1)
            return false;
        return attachments[0].PathTable == WaypointTables.MangosCreatureMovement
            ? await database.GetMangosCreatureMovement(spawn.Guid) is not { Count: > 0 }
            : await database.GetCreatureAddon(spawn.Entry, spawn.Guid) == null;
    }

    private async Task<IQuery?> CreateQuery(ICreature spawn, List<TrackPoint> points, bool run, string? name, bool ofEntry)
    {
        if (attachments.Count == 0)
            return null;
        var attachment = attachments[0];
        var query = Queries.BeginTransaction(DataDatabaseType.World);
        query.Comment($"{name} ({spawn.Entry}){(ofEntry ? "" : $", guid {spawn.Guid}")}: path from the sniff");
        if (ofEntry)
        {
            var template = attachment.EntryPathNeedsAddon ? await database.GetCreatureTemplateAddon(spawn.Entry) : null;
            var entryPathId = template is { PathId: > 0 } ? template.PathId : await attachment.FindEntryPathId(database, spawn.Entry);
            AddPoints(query, attachment.EntryPathTable, entryPathId, points, run, Comment(name, spawn, true));
            if (attachment.EntryPathNeedsAddon)
                query.Add(addons.TryUpdate(new CreatureAddonUpdate { Key = spawn.Entry, IsTemplate = true, RowExists = template != null, PathId = entryPathId }));
            query.Add(attachment.EnableMovement(spawn.Guid));
            return query.Close();
        }

        var addon = await database.GetCreatureAddon(spawn.Entry, spawn.Guid);
        // the path of the template addon is shared by every spawn, only a path of the spawn itself is replaced
        var pathId = attachment.ResolveAttachedPathId(spawn.Guid, addon, spawn.MovementType) ?? await attachment.FindPathId(database, spawn.Guid);
        AddPoints(query, attachment.PathTable, pathId, points, run, Comment(name, spawn, false));
        // a row of the spawn replaces the whole template addon: keep its values
        if (attachment.PathTable != WaypointTables.MangosCreatureMovement && addon == null && await database.GetCreatureTemplateAddon(spawn.Entry) is { } shared)
            query.Add(addons.TryUpdate(new CreatureAddonUpdate { Key = spawn.Guid, Current = shared }));
        query.Add(attachment.Attach(spawn.Guid, pathId));
        return query.Close();
    }

    private static string Comment(string? name, ICreature spawn, bool ofEntry) => ofEntry ? $"{name} - path" : $"{name} - guid {spawn.Guid}";

    private void AddPoints(IMultiQuery query, WaypointTables table, uint pathId, List<TrackPoint> points, bool run, string comment)
    {
        var firstId = schema?.FirstPointId(table) ?? 1;
        var rows = points.Select((p, i) => new Point(pathId, firstId + (uint)i, p, run)).ToList();
        switch (table)
        {
            case WaypointTables.MangosCreatureMovement:
                query.Add(mangosMovement.Delete(rows[0]));
                query.Add(mangosMovement.BulkInsert(rows));
                break;
            case WaypointTables.MangosCreatureMovementTemplate:
                query.Add(mangosTemplate.Delete(rows[0]));
                query.Add(mangosTemplate.BulkInsert(rows));
                break;
            default:
                query.Add(waypointData.Delete(rows[0]));
                query.Add(waypointData.BulkInsert(rows));
                query.Add(pathHeader.TryUpdate(new WaypointPathHeader { PathId = pathId, MoveType = run ? 1 : 0, Comment = comment }));
                break;
        }
    }

    private sealed class Point : IWaypointData, IMangosCreatureMovement, IMangosCreatureMovementTemplate
    {
        private readonly TrackPoint point;

        public Point(uint pathId, uint pointId, TrackPoint point, bool run)
        {
            this.point = point;
            PathId = pathId;
            PointId = pointId;
            MoveType = run ? 1 : 0;
        }

        public uint PathId { get; }
        public uint PointId { get; }
        public uint Guid => PathId;
        public uint Entry => PathId;
        /// <summary>The first path of the entry</summary>
        uint IMangosCreatureMovementTemplate.PathId => 0;
        float IMangosCreatureMovementTemplate.Orientation => Orientation ?? MangosNoOrientation;
        public float X => point.Position.X;
        public float Y => point.Position.Y;
        public float Z => point.Position.Z;
        public float? Orientation => point.WaitMs is > 0 ? point.Orientation : null;
        float IMangosCreatureMovement.Orientation => Orientation ?? MangosNoOrientation;
        public float? Velocity => null;
        public uint Delay => point.WaitMs ?? 0;
        public uint WaitTime => Delay;
        public bool? SmoothTransition => null;
        public int MoveType { get; }
        public int Action => 0;
        public byte ActionChance => 100;
        public uint ScriptId => 0;
        public string? Comment => null;

        public UniversalWaypoint ToUniversal() => new()
        {
            PathId = PathId, PointId = PointId, X = X, Y = Y, Z = Z, Orientation = Orientation, Delay = Delay,
            MoveType = MoveType, Action = Action, ActionChance = ActionChance
        };
    }
}
