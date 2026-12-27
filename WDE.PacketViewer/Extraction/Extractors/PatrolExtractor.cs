using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Threading;
using System.Threading.Tasks;
using WDE.Common.CoreVersion;
using WDE.Common.Database;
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
    private readonly IQueryGenerator<IWaypointData> waypointData;
    private readonly IQueryGenerator<IMangosCreatureMovement> mangosMovement;
    private readonly IQueryGenerator<IWaypointPathHeader> pathHeader;
    private readonly IQueryGenerator<CreatureAddonUpdate> addons;

    public PatrolExtractor(ICachedDatabaseProvider database,
        IEnumerable<ICreaturePathAttachmentProvider> attachments,
        IQueryGenerator<IWaypointData> waypointData,
        IQueryGenerator<IMangosCreatureMovement> mangosMovement,
        IQueryGenerator<IWaypointPathHeader> pathHeader,
        IQueryGenerator<CreatureAddonUpdate> addons)
    {
        this.database = database;
        this.attachments = attachments.ToList();
        this.waypointData = waypointData;
        this.mangosMovement = mangosMovement;
        this.pathHeader = pathHeader;
        this.addons = addons;
    }

    public string Kind => "patrol";
    public string Description => "Waypoint paths of patrolling creatures (loops, back and forth, or the part which was seen)";

    public async Task Extract(SniffExtractionContext context, List<SniffCandidate> result, CancellationToken token)
    {
        var walkers = context.Creatures.Where(c => !c.IsSummon && c.WasAlreadyThere && c.Tracks.Count > 0 && c.RandomRatio <= RandomMovementRatio);
        var withoutSpawn = new Dictionary<uint, List<(SniffedObject unit, PatrolPath path, List<int> packets)>>();
        foreach (var group in walkers.GroupBy(c => c.DatabaseGuid is { } guid ? "db" + guid : c.GuidString))
        {
            token.ThrowIfCancellationRequested();
            var units = group.ToList();
            var unit = units[0];
            var path = PatrolPathFinder.Find(units.SelectMany(u => u.Tracks).ToList());
            if (path == null)
                continue;

            var notes = new List<string> { path.Reason };
            var name = $"{unit.Name ?? "creature"} ({unit.Entry})";
            var packets = units.SelectMany(u => u.Tracks).Select(t => t.FirstPacket).Order().Take(5).ToList();
            var guids = units.Select(u => u.GuidString).ToList();

            if (unit.DatabaseCreature is not { } spawn)
            {
                if (!context.OnlyEntry.HasValue)
                {
                    if (!withoutSpawn.TryGetValue(unit.Entry, out var others))
                        others = withoutSpawn[unit.Entry] = new();
                    others.Add((unit, path, packets));
                    continue;
                }
                notes.Add("The creature has no spawn in the database: add the spawn first (kind 'spawn')");
                result.Add(new SniffCandidate
                {
                    Id = $"patrol:{unit.GuidString}", Kind = Kind, Entry = unit.Entry, SniffGuids = guids, Packets = packets, Notes = notes,
                    Title = $"{name}: a path, but no spawn", Confidence = ExtractionConfidence.Low, Details = Details(path, path.Points)
                });
                continue;
            }

            var points = PatrolPathFinder.StartAt(path, new Vector3(spawn.X, spawn.Y, spawn.Z));
            var existing = await ExistingPath(spawn);
            if (existing is { Count: > 1 })
            {
                if (!context.IncludeExisting)
                    continue;
                notes.Add($"The spawn has a path of {existing.Count} points already, applying replaces it. The new points are up to " +
                          $"{points.Max(p => PatrolPathFinder.DistanceTo(existing, p.Position)):0.#} yd from it");
            }
            if (path.Shape == PatrolShape.Partial)
                notes.Add("The end of the path was not seen: the creature would walk straight from the last point to the first one");
            if (path.Speed > RunSpeed)
                notes.Add($"It runs ({path.Speed:0.#} yd/s)");
            if (unit.AlternativeSpawns.Count > 0)
                notes.Add($"Other spawns of the entry at the same place: {string.Join(", ", unit.AlternativeSpawns)}");

            result.Add(new SniffCandidate
            {
                Id = $"patrol:{spawn.Guid}", Kind = Kind, Entry = unit.Entry, DatabaseGuid = spawn.Guid, SniffGuids = guids, Packets = packets,
                Notes = notes, Confidence = path.Confidence, Details = Details(path, points),
                Title = $"{name}: {path.Shape} path, {points.Count} points, {path.Length:0} yd",
                CreateQuery = _ => CreateQuery(spawn, points, path.Speed > RunSpeed, unit.Name)
            });
        }

        // one line per entry: a walker without a spawn has nothing to apply yet
        foreach (var (entry, units) in withoutSpawn)
            result.Add(new SniffCandidate
            {
                Id = $"patrol:entry{entry}", Kind = Kind, Entry = entry, Confidence = ExtractionConfidence.Low,
                SniffGuids = units.Select(u => u.unit.GuidString).Take(20).ToList(), Packets = units.SelectMany(u => u.packets).Order().Take(5).ToList(),
                Title = $"{units[0].unit.Name ?? "creature"} ({entry}): {(units.Count == 1 ? "a path" : $"{units.Count} paths")}, but no spawn",
                Notes = new List<string>
                {
                    "The creatures have no spawn in the database: add the spawns first (kind 'spawn'), then look for the paths again",
                    "The points of the paths are listed when only this entry is asked for"
                },
                Details = units.Take(20).Select(u => new
                {
                    guid = u.unit.GuidString, shape = u.path.Shape.ToString(), length = u.path.Length, points = u.path.Points.Count
                }).ToList()
            });
    }

    private static object Details(PatrolPath path, List<TrackPoint> points) => new
    {
        shape = path.Shape.ToString(),
        length = path.Length,
        speed = path.Speed,
        points = points.Select(p => new { x = p.Position.X, y = p.Position.Y, z = p.Position.Z, waitMs = p.WaitMs is > 0 ? p.WaitMs : null, o = p.Orientation }).ToList()
    };

    private async Task<IReadOnlyList<TrackPoint>?> ExistingPath(ICreature spawn)
    {
        foreach (var attachment in attachments)
        {
            IBaseCreatureAddon? addon = await database.GetCreatureAddon(spawn.Entry, spawn.Guid);
            addon ??= await database.GetCreatureTemplateAddon(spawn.Entry);
            if (attachment.ResolveAttachedPathId(spawn.Guid, addon, spawn.MovementType) is not { } pathId)
                continue;
            IEnumerable<IWaypoint>? points = attachment.PathTable == WaypointTables.MangosCreatureMovement
                ? await database.GetMangosCreatureMovement(pathId)
                : await database.GetWaypointData(pathId);
            return points?.Select(p => new TrackPoint(new Vector3(p.X, p.Y, p.Z))).ToList();
        }
        return null;
    }

    private async Task<IQuery?> CreateQuery(ICreature spawn, List<TrackPoint> points, bool run, string? name)
    {
        if (attachments.Count == 0)
            return null;
        var attachment = attachments[0];
        var addon = await database.GetCreatureAddon(spawn.Entry, spawn.Guid);
        // the path of the template addon is shared by every spawn, only a path of the spawn itself is replaced
        var pathId = attachment.ResolveAttachedPathId(spawn.Guid, addon, spawn.MovementType) ?? attachment.AllocatePathId(spawn.Guid);

        var query = Queries.BeginTransaction(DataDatabaseType.World);
        query.Comment($"{name} ({spawn.Entry}), guid {spawn.Guid}: path from the sniff");
        if (attachment.PathTable == WaypointTables.MangosCreatureMovement)
        {
            var rows = points.Select((p, i) => (IMangosCreatureMovement)new Point(pathId, (uint)i + 1, p, run)).ToList();
            query.Add(mangosMovement.Delete(rows[0]));
            query.Add(mangosMovement.BulkInsert(rows));
        }
        else
        {
            var rows = points.Select((p, i) => (IWaypointData)new Point(pathId, (uint)i + 1, p, run)).ToList();
            query.Add(waypointData.Delete(rows[0]));
            query.Add(waypointData.BulkInsert(rows));
            query.Add(pathHeader.TryUpdate(new WaypointPathHeader { PathId = pathId, MoveType = run ? 1 : 0, Comment = $"{name} - guid {spawn.Guid}" }));
            // a row of the spawn replaces the whole template addon: keep its values
            if (addon == null && await database.GetCreatureTemplateAddon(spawn.Entry) is { } template)
                query.Add(addons.TryUpdate(new CreatureAddonUpdate { Key = spawn.Guid, Current = template }));
        }
        query.Add(attachment.Attach(spawn.Guid, pathId));
        return query.Close();
    }

    private sealed class Point : IWaypointData, IMangosCreatureMovement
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
