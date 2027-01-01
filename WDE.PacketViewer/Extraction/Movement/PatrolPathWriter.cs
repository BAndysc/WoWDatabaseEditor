using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using WDE.Common.CoreVersion;
using WDE.Common.Database;
using WDE.Module.Attributes;
using WDE.PacketViewer.Extraction.Verification;
using WDE.QueryGenerators.Base;
using WDE.QueryGenerators.Models;
using WDE.SqlQueryGenerator;

namespace WDE.PacketViewer.Extraction.Movement;

/// <summary>Writes the path which a creature walked into the tables of the current core.</summary>
[AutoRegister]
[SingleInstance]
public class PatrolPathWriter
{
    /// <summary>creature_movement: the unit keeps its direction.</summary>
    private const float MangosNoOrientation = 100;

    private readonly ICachedDatabaseProvider database;
    private readonly ICreaturePathAttachmentProvider? attachment;
    private readonly IWaypointSchemaInfoProvider? schema;
    private readonly IQueryGenerator<IWaypointData> waypointData;
    private readonly IQueryGenerator<IMangosCreatureMovement> mangosMovement;
    private readonly IQueryGenerator<IMangosCreatureMovementTemplate> mangosTemplate;
    private readonly IQueryGenerator<IMangosWaypoint> mangosPaths;
    private readonly IQueryGenerator<IMangosWaypointsPathName> mangosNames;
    private readonly IQueryGenerator<IWaypointPathHeader> pathHeader;
    private readonly IQueryGenerator<CreatureAddonUpdate> addons;

    public PatrolPathWriter(ICachedDatabaseProvider database,
        IEnumerable<ICreaturePathAttachmentProvider> attachments,
        IEnumerable<IWaypointSchemaInfoProvider> schemas,
        IQueryGenerator<IWaypointData> waypointData,
        IQueryGenerator<IMangosCreatureMovement> mangosMovement,
        IQueryGenerator<IMangosCreatureMovementTemplate> mangosTemplate,
        IQueryGenerator<IMangosWaypoint> mangosPaths,
        IQueryGenerator<IMangosWaypointsPathName> mangosNames,
        IQueryGenerator<IWaypointPathHeader> pathHeader,
        IQueryGenerator<CreatureAddonUpdate> addons)
    {
        this.database = database;
        attachment = attachments.FirstOrDefault();
        schema = schemas.FirstOrDefault();
        this.waypointData = waypointData;
        this.mangosMovement = mangosMovement;
        this.mangosTemplate = mangosTemplate;
        this.mangosPaths = mangosPaths;
        this.mangosNames = mangosNames;
        this.pathHeader = pathHeader;
        this.addons = addons;
    }

    /// <summary>How a creature walks the path on the current core.</summary>
    public MovementType MovementOf(PatrolPath path) =>
        attachment == null ? MovementType.Waypoint : path.IsCyclic ? attachment.ClosedSpline(path.Flies)
            : path.Shape == PatrolShape.BackAndForth && path.StopsAreSameBothWays ? attachment.BackAndForth : MovementType.Waypoint;

    /// <summary>A quarter of the speed.</summary>
    private const float SpeedTolerance = 0.25f;

    /// <summary>On a core whose paths have no speed the creature can go faster or slower than it was seen.</summary>
    /// <param name="path">which it was seen going</param>
    /// <param name="entry">of the creature</param>
    /// <param name="runsByScript">what its script sets when it spawns, null = nothing</param>
    /// <returns>null = the creature goes as fast as seen</returns>
    public string? SpeedNote(PatrolPath path, uint entry, bool? runsByScript = null)
    {
        if (attachment == null || database.GetCachedCreatureTemplate(entry) is not { } template)
            return null;
        var columns = schema?.Columns(attachment.PathTable) ?? WaypointColumns.None;
        if ((columns & (WaypointColumns.Velocity | WaypointColumns.PathHeader)) != 0)
            return null;
        if (NeedsRun(path, entry, runsByScript) && attachment.RunFromSpawn(0) != null)
            return $"It runs ({path.Speed:0.#} yd/s): the spawn gets the setting for that, when it has none yet";
        var pointsTellGait = columns.HasFlag(WaypointColumns.MoveType);
        var runs = pointsTellGait ? Runs(path, entry) : runsByScript ?? false;
        float walkSpeed = template.SpeedWalk * PathTravel.WalkSpeed, runSpeed = template.SpeedRun * PathTravel.RunSpeed;
        if (IsSeen(runs ? runSpeed : walkSpeed))
            return null;
        if (!pointsTellGait && IsSeen(runs ? walkSpeed : runSpeed))
            return runs ? "It was seen walking, but its script lets it run from its spawn on: this spawn needs a script which lets it walk"
                : $"It runs ({path.Speed:0.#} yd/s), but the paths of this core do not tell that: its script has to let it run when it spawns, else it walks";
        return path.OwnSpeed is not { } seen ? null
            : $"It went {seen:0.#} yd/s. The paths of this core have no speed, so it goes with the {(runs ? "run" : "walk")} speed of its template: {(runs ? runSpeed : walkSpeed):0.#} yd/s";

        bool IsSeen(float speed) => IsSpeedOf(path, speed);
    }

    /// <summary>Big creatures walk faster than others run: what is closer to the speeds of its template counts.</summary>
    public bool Runs(PatrolPath path, uint entry)
    {
        if (path.Speed <= 0 || database.GetCachedCreatureTemplate(entry) is not { SpeedWalk: > 0, SpeedRun: > 0 } template)
            return path.IsRun;
        float walk = template.SpeedWalk * PathTravel.WalkSpeed, run = template.SpeedRun * PathTravel.RunSpeed;
        return run > walk ? path.Speed > MathF.Sqrt(walk * run) : path.IsRun;
    }

    private static bool IsSpeedOf(PatrolPath path, float speed) => MathF.Abs(speed - path.Speed) <= path.Speed * SpeedTolerance;

    /// <summary>The creature would walk, because the paths of the core don't tell that it runs.</summary>
    private bool NeedsRun(PatrolPath path, uint entry, bool? runsByScript) =>
        attachment != null && runsByScript != true && ((schema?.Columns(attachment.PathTable) ?? WaypointColumns.None) & (WaypointColumns.Velocity | WaypointColumns.PathHeader | WaypointColumns.MoveType)) == 0
        && database.GetCachedCreatureTemplate(entry) is { } template && !IsSpeedOf(path, template.SpeedWalk * PathTravel.WalkSpeed) && IsSpeedOf(path, template.SpeedRun * PathTravel.RunSpeed);

    /// <summary>The points as the tables need them: the way back is not there when the core goes it by itself.</summary>
    /// <param name="path">all of it</param>
    /// <param name="near">it begins as close as possible to that place</param>
    public List<TrackPoint> PointsOf(PatrolPath path, Vector3 near) =>
        MovementOf(path) == MovementType.LinearPath ? PatrolPathFinder.OneWay(path, near) : PatrolPathFinder.StartAt(path, near);

    /// <summary>What the table of the paths of spawns calls a point.</summary>
    /// <param name="index">in the points of the path</param>
    public uint PointId(int index) => (attachment == null ? 1 : schema?.FirstPointId(attachment.PathTable) ?? 1) + (uint)index;

    /// <summary>The path belongs to the entry when it has a single spawn, and that spawn has no path or addon of its own
    /// (it would be used instead).</summary>
    public async Task<bool> IsOfEntry(ICreature spawn, IReadOnlyCollection<ICreature> spawnsOfEntry)
    {
        // (one which can be another creature as well would have no path then)
        if (attachment == null || spawnsOfEntry.Count != 1 || spawn is ChosenCreature)
            return false;
        return attachment.PathTable == WaypointTables.MangosCreatureMovement
            ? await database.GetMangosCreatureMovement(spawn.Guid) is not { Count: > 0 }
            : await database.GetCreatureAddon(spawn.Entry, spawn.Guid) == null;
    }

    public static string CommentOf(string? name, ICreature spawn, bool ofEntry) => ofEntry ? $"{name} - path" : $"{name} - guid {spawn.Guid}";

    /// <summary>The way as the 3D view draws it, with the way back.</summary>
    public static List<UniversalWaypoint> Preview(PatrolPath path, ICreature spawn) =>
        [.. PatrolPathFinder.StartAt(path, new Vector3(spawn.X, spawn.Y, spawn.Z)).Select((p, i) => new Point(0, (uint)i + 1, p, path, path.IsRun, path.IsSmooth).ToUniversal())];

    /// <param name="spawn">which walks it</param>
    /// <param name="path">all of it</param>
    /// <param name="name">of the creature</param>
    /// <param name="ofEntry">all spawns of the entry get it</param>
    /// <param name="hasNewAddon">the same query has written an addon row of the spawn before</param>
    /// <param name="runsByScript">what its script sets when it spawns, null = nothing</param>
    /// <returns>null = the core has no paths of creatures</returns>
    public async Task<IQuery?> Write(ICreature spawn, PatrolPath path, string? name, bool ofEntry, bool hasNewAddon = false, bool? runsByScript = null)
    {
        if (attachment == null)
            return null;
        var movement = MovementOf(path);
        var points = PointsOf(path, new Vector3(spawn.X, spawn.Y, spawn.Z));
        var query = Queries.BeginTransaction(DataDatabaseType.World);
        query.Comment($"{name} ({spawn.Entry}){(ofEntry ? "" : $", guid {spawn.Guid}")}: path from the sniff");
        if (NeedsRun(path, spawn.Entry, runsByScript) && attachment.RunFromSpawn(spawn.Guid) is { } run)
            query.Add(run);
        if (ofEntry)
        {
            var template = attachment.EntryPathNeedsAddon ? await database.GetCreatureTemplateAddon(spawn.Entry) : null;
            var entryPathId = await PathIdOf(attachment, spawn, template, true);
            AddPoints(query, attachment.EntryPathTable, entryPathId, points, path, Runs(path, spawn.Entry), CommentOf(name, spawn, true));
            if (attachment.EntryPathNeedsAddon)
                query.Add(addons.TryUpdate(attachment.EntryAddon(spawn.Entry, template, entryPathId, movement)));
            query.Add(attachment.EnableMovement(spawn.Guid, movement));
            return query.Close();
        }

        var addon = await database.GetCreatureAddon(spawn.Entry, spawn.Guid);
        var pathId = await PathIdOf(attachment, spawn, addon, false);
        AddPoints(query, attachment.PathTable, pathId, points, path, Runs(path, spawn.Entry), CommentOf(name, spawn, false));
        // a row of the spawn replaces the whole template addon: keep its values
        if (attachment.PathTable != WaypointTables.MangosCreatureMovement && addon == null && !hasNewAddon && await database.GetCreatureTemplateAddon(spawn.Entry) is { } shared)
        {
            query.Add(addons.TryUpdate(attachment.EntryAddon(spawn.Entry, shared, pathId, movement) with { Key = spawn.Guid, IsTemplate = false, RowExists = false, Current = shared }));
            query.Add(attachment.EnableMovement(spawn.Guid, movement));
        }
        else
            query.Add(attachment.Attach(spawn.Guid, pathId, movement));
        return query.Close();
    }

    /// <param name="attachment">of the core</param>
    /// <param name="spawn">which walks it</param>
    /// <param name="addon">of the entry, or of the spawn: the path of the template addon is shared by every spawn, only a path of the spawn itself is replaced</param>
    /// <param name="ofEntry">all spawns of the entry get it</param>
    private async Task<uint> PathIdOf(ICreaturePathAttachmentProvider attachment, ICreature spawn, IBaseCreatureAddon? addon, bool ofEntry) =>
        attachment.ResolveAttachedPathId(spawn.Guid, addon, spawn.MovementType) ?? await (ofEntry ? attachment.FindEntryPathId(database, spawn.Entry) : attachment.FindPathId(database, spawn.Guid));

    /// <summary>The path as it is in the database after <see cref="Write"/>.</summary>
    /// <returns>null = the core has no paths of creatures</returns>
    internal async Task<SpawnPath?> AfterWrite(ICreature spawn, IReadOnlyList<TrackPoint> points, bool ofEntry)
    {
        if (attachment == null)
            return null;
        IBaseCreatureAddon? addon = !ofEntry ? await database.GetCreatureAddon(spawn.Entry, spawn.Guid) : attachment.EntryPathNeedsAddon ? await database.GetCreatureTemplateAddon(spawn.Entry) : null;
        return new SpawnPath(ofEntry ? attachment.EntryPathTable : attachment.PathTable, await PathIdOf(attachment, spawn, addon, ofEntry),
            [.. points.Select((p, i) => new SpawnPathPoint(PointId(i), p.Position, false, false, (uint)TimeRounding.Nearest(p.WaitMs ?? 0), p.Orientation != null))]);
    }

    /// <summary>A path which belongs to no creature (waypoint_path of CMaNGOS).</summary>
    public void WriteShared(IMultiQuery query, uint pathId, PatrolPath path, Vector3 near, string name) =>
        WriteShared(query, pathId, [.. PointsOf(path, near).Select((p, i) => new Point(pathId, (uint)i + 1, p, path, path.IsRun, IsSmooth(path)))], name);

    /// <summary>Takes the path away from a spawn and makes a shared one of it. Scripts of its points stay.</summary>
    /// <returns>false = the spawn has no path</returns>
    public async Task<bool> MoveToShared(IMultiQuery query, uint pathId, ICreature spawn, string name)
    {
        if (await database.GetMangosCreatureMovement(spawn.Guid) is not { Count: > 0 } own)
            return false;
        WriteShared(query, pathId, [.. own.Select(p => new MovedPoint(pathId, p))], name);
        query.Add(mangosMovement.TryDelete(own[0]));
        return true;
    }

    private void WriteShared(IMultiQuery query, uint pathId, IReadOnlyList<IMangosWaypoint> rows, string name)
    {
        query.Add(mangosPaths.TryDelete(rows[0]));
        query.Add(mangosPaths.TryBulkInsert(rows));
        query.Add(mangosNames.TryUpdate(new PathName(pathId, name)));
    }

    private void AddPoints(IMultiQuery query, WaypointTables table, uint pathId, List<TrackPoint> points, PatrolPath path, bool runs, string comment)
    {
        var firstId = schema?.FirstPointId(table) ?? 1;
        var rows = points.Select((p, i) => new Point(pathId, firstId + (uint)i, p, path, runs, IsSmooth(path))).ToList();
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
                query.Add(pathHeader.TryUpdate(new WaypointPathHeader
                {
                    PathId = pathId, MoveType = MoveTypeOf(runs), Flags = path.IsCyclic || path.IsSmooth ? IWaypointPathHeader.ExactSplinePath : 0, Velocity = path.OwnSpeed, Comment = comment
                }));
                break;
        }
    }

    /// <summary>A core with a movement for closed splines needs no curves between the points.</summary>
    private bool IsSmooth(PatrolPath path) => path.IsSmooth && (!path.IsCyclic || MovementOf(path) == MovementType.Waypoint);

    private static int MoveTypeOf(bool runs) => runs ? 1 : 0;

    private sealed record PathName(uint PathId, string Name) : IMangosWaypointsPathName;

    /// <summary>A point of a path of a spawn in another path.</summary>
    private sealed class MovedPoint(uint pathId, IMangosCreatureMovement point) : IMangosWaypoint
    {
        public uint PathId => pathId;
        public uint PointId => point.PointId;
        public float X => point.X;
        public float Y => point.Y;
        public float Z => point.Z;
        public float Orientation => point.Orientation;
        public uint WaitTime => point.WaitTime;
        public uint ScriptId => point.ScriptId;
        public string? Comment => point.Comment;
        public UniversalWaypoint ToUniversal() => point.ToUniversal();
    }

    private sealed class Point : IWaypointData, IMangosCreatureMovement, IMangosCreatureMovementTemplate, IMangosWaypoint
    {
        private readonly TrackPoint point;

        public Point(uint pathId, uint pointId, TrackPoint point, PatrolPath path, bool runs, bool isSmooth)
        {
            this.point = point;
            PathId = pathId;
            PointId = pointId;
            MoveType = MoveTypeOf(runs);
            Velocity = path.OwnSpeed;
            SmoothTransition = isSmooth ? true : null;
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
        float IMangosWaypoint.Orientation => Orientation ?? MangosNoOrientation;
        public float? Velocity { get; }
        public uint Delay => (uint)TimeRounding.Nearest(point.WaitMs ?? 0);
        public uint WaitTime => Delay;
        public bool? SmoothTransition { get; }
        public int MoveType { get; }
        public int Action => 0;
        public byte ActionChance => 100;
        public uint ScriptId => 0;
        public string? Comment => null;

        public UniversalWaypoint ToUniversal() => new()
        {
            PathId = PathId, PointId = PointId, X = X, Y = Y, Z = Z, Orientation = Orientation, Delay = Delay,
            MoveType = MoveType, Velocity = Velocity, SmoothTransition = SmoothTransition, Action = Action, ActionChance = ActionChance
        };
    }
}
