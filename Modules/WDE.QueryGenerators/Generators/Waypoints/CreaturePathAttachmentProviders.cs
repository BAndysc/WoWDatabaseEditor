using System.Collections.Generic;
using System.Linq;
using WDE.Common.CoreVersion;
using WDE.Common.Database;
using WDE.Module.Attributes;
using WDE.QueryGenerators.Base;
using WDE.QueryGenerators.Models;
using WDE.SqlQueryGenerator;

namespace WDE.QueryGenerators.Generators.Waypoints;

// Creature-attached waypoint paths per core family:
// - Trinity: creature_addon.path_id (waypointPathId on Cata, PathId on master) points to waypoint_data (waypoint_path_node
//   on master); a per-guid creature_addon row overrides creature_template_addon. Path id convention
//   is creature guid * 10. Waypoint movement = creature.MovementType 2.
// - CMaNGOS: creature_movement is keyed directly by the creature guid, only MovementType matters.

internal abstract class BaseTrinityCreaturePathAttachmentProvider : ICreaturePathAttachmentProvider
{
    /// <summary>The ids of the paths of a spawn begin with its guid, and of an entry with the entry.</summary>
    private const uint PathsOfSpawn = 10, PathsOfEntry = 100;

    protected abstract string AddonPathColumn { get; }
    /// <summary>For <see cref="MovementType.SplinePath"/>. Null = the core doesn't know it.</summary>
    protected virtual string? AddonSplinePathColumn => null;

    public WaypointTables PathTable => WaypointTables.WaypointData;

    public MovementType ClosedSpline(bool flies) => AddonSplinePathColumn != null ? MovementType.SplinePath : MovementType.Waypoint;

    private bool IsSpline(MovementType movement) => AddonSplinePathColumn != null && movement == MovementType.SplinePath;

    /// <summary>The movements which the core doesn't know become a usual path.</summary>
    private MovementType Known(MovementType movement) => IsSpline(movement) ? movement : MovementType.Waypoint;

    /// <summary>The core wants only one of the two paths.</summary>
    private IEnumerable<(string Column, uint PathId)> PathColumns(uint pathId, MovementType movement)
    {
        yield return (AddonPathColumn, IsSpline(movement) ? 0 : pathId);
        if (AddonSplinePathColumn != null)
            yield return (AddonSplinePathColumn, IsSpline(movement) ? pathId : 0);
    }

    private IUpdateQuery SetPath(IMultiQuery multi, uint creatureGuid, uint pathId, MovementType movement)
    {
        var update = multi.Table(DatabaseTable.WorldTable("creature_addon")).Where(row => row.Column<uint>("guid") == creatureGuid).ToUpdateQuery();
        foreach (var (column, value) in PathColumns(pathId, movement))
            update = update.Set(column, value);
        return update;
    }

    public CreatureAddonUpdate EntryAddon(uint entry, ICreatureTemplateAddon? current, uint pathId, MovementType movement) => new()
    {
        Key = entry, IsTemplate = true, RowExists = current != null, PathId = IsSpline(movement) ? 0 : pathId,
        SplinePathId = IsSpline(movement) ? pathId : current is { SplinePathId: > 0 } ? 0 : null
    };

    public uint? ResolveAttachedPathId(uint creatureGuid, IBaseCreatureAddon? addon, MovementType movementType) => addon switch
    {
        { SplinePathId: > 0 } when IsSpline(movementType) => addon.SplinePathId,
        { PathId: > 0 } => addon.PathId,
        _ => null
    };

    public PathIdRange PathIdsOf(uint creatureGuid) => new(creatureGuid * PathsOfSpawn, PathsOfSpawn);

    public IQuery Attach(uint creatureGuid, uint pathId, MovementType movement)
    {
        var multi = Queries.BeginTransaction(DataDatabaseType.World);
        multi.Table(DatabaseTable.WorldTable("creature_addon")).InsertIgnore(new { guid = creatureGuid });
        SetPath(multi, creatureGuid, pathId, movement).Update();
        multi.Add(MovementTypeSql.Set(creatureGuid, (int)Known(movement)));
        return multi.Close();
    }

    public IQuery Detach(uint creatureGuid, uint pathId)
    {
        var multi = Queries.BeginTransaction(DataDatabaseType.World);
        multi.Table(DatabaseTable.WorldTable("creature_addon")).InsertIgnore(new { guid = creatureGuid });
        SetPath(multi, creatureGuid, 0, MovementType.Idle).Update();
        multi.Add(MovementTypeSql.Set(creatureGuid, 0));
        return multi.Close();
    }

    // the creature editor definitions flatten creature_addon as a foreign table, so the attachment
    // is expressible as plain document field updates
    public IReadOnlyList<(string column, long value)> AttachFields(uint pathId, MovementType movement) =>
        [.. PathColumns(pathId, movement).Select(c => ($"creature_addon.{c.Column}", (long)c.PathId)), ("MovementType", (long)Known(movement))];

    public IReadOnlyList<(string column, long value)> DetachFields() =>
        [.. PathColumns(0, MovementType.Idle).Select(c => ($"creature_addon.{c.Column}", 0L)), ("MovementType", 0)];

    public WaypointTables EntryPathTable => WaypointTables.WaypointData;

    public PathIdRange EntryPathIdsOf(uint entry) => new(entry * PathsOfEntry, PathsOfEntry);

    public bool EntryPathNeedsAddon => true;

    public IQuery EnableMovement(uint creatureGuid, MovementType movement) => MovementTypeSql.Set(creatureGuid, (int)Known(movement));

    public IReadOnlyList<(string column, long value)> EnableMovementFields() => new (string, long)[] { ("MovementType", 2) };
}

[AutoRegister]
[SingleInstance]
[RequiresCore("TrinityWrath", "Azeroth")]
internal class TrinityCreaturePathAttachmentProvider : BaseTrinityCreaturePathAttachmentProvider
{
    protected override string AddonPathColumn => "path_id";
}

[AutoRegister]
[SingleInstance]
[RequiresCore("TrinityCata")]
internal class TrinityCataCreaturePathAttachmentProvider : BaseTrinityCreaturePathAttachmentProvider
{
    protected override string AddonPathColumn => "waypointPathId";
    protected override string AddonSplinePathColumn => "cyclicSplinePathId";
}

[AutoRegister]
[SingleInstance]
[RequiresCore("TrinityMaster")]
internal class TrinityMasterCreaturePathAttachmentProvider : BaseTrinityCreaturePathAttachmentProvider
{
    protected override string AddonPathColumn => "PathId";
}

[AutoRegister]
[SingleInstance]
[RequiresCore("CMaNGOS-WoTLK", "CMaNGOS-TBC", "CMaNGOS-Classic")]
internal class MangosCreaturePathAttachmentProvider : ICreaturePathAttachmentProvider
{
    public WaypointTables PathTable => WaypointTables.MangosCreatureMovement;

    // creature_movement is keyed by the creature guid itself, so the actual "has a path" signal is
    // the movement type - an idle creature with no rows must read as unattached, not as an empty path
    public uint? ResolveAttachedPathId(uint creatureGuid, IBaseCreatureAddon? addon, MovementType movementType) =>
        movementType.HasPath() ? creatureGuid : null;

    public PathIdRange PathIdsOf(uint creatureGuid) => new(creatureGuid, 1);

    public IQuery Attach(uint creatureGuid, uint pathId, MovementType movement) => MovementTypeSql.Set(creatureGuid, (int)movement);

    public MovementType BackAndForth => MovementType.LinearPath;

    // (the core always makes a flight of it)
    public MovementType ClosedSpline(bool flies) => flies ? MovementType.SplinePath : MovementType.Waypoint;

    public IQuery Detach(uint creatureGuid, uint pathId) => MovementTypeSql.Set(creatureGuid, 0);

    public IReadOnlyList<(string column, long value)> AttachFields(uint pathId, MovementType movement) => [("MovementType", (long)movement)];

    public IReadOnlyList<(string column, long value)> DetachFields() => new (string, long)[]
    {
        ("MovementType", 0),
    };

    public WaypointTables EntryPathTable => WaypointTables.MangosCreatureMovementTemplate;

    public PathIdRange EntryPathIdsOf(uint entry) => new(entry, 1);

    public bool EntryPathNeedsAddon => false;

    public IQuery EnableMovement(uint creatureGuid, MovementType movement) => MovementTypeSql.Set(creatureGuid, (int)movement);

    public IReadOnlyList<(string column, long value)> EnableMovementFields() => new (string, long)[] { ("MovementType", 2) };

    /// <summary>creature_spawn_data_template "GENERIC - SPAWN FLAG RUN", the same one in the databases of all three expansions.</summary>
    private const uint RunTemplate = 1;

    public IQuery RunFromSpawn(uint creatureGuid) =>
        Queries.Table(DatabaseTable.WorldTable("creature_spawn_data")).InsertIgnore(new { Guid = creatureGuid, Id = RunTemplate, __comment = "runs" });
}

internal static class MovementTypeSql
{
    public static IQuery Set(uint creatureGuid, int movementType) =>
        Queries.Table(DatabaseTable.WorldTable("creature"))
            .Where(row => row.Column<uint>("guid") == creatureGuid)
            .Set("MovementType", movementType)
            .Update();
}

// --- per-core waypoint schema info (path-id columns per table family) ---------------------------

internal abstract class BaseNonMasterTrinityWaypointSchemaInfoProvider : IWaypointSchemaInfoProvider
{
    public string? PathIdColumn(WaypointTables table) => table switch
    {
        WaypointTables.WaypointData => "id",
        WaypointTables.SmartScriptWaypoint => "entry",
        WaypointTables.ScriptWaypoint => "entry",
        _ => null,
    };

    public string? TableName(WaypointTables table) => table switch
    {
        WaypointTables.WaypointData => "waypoint_data",
        WaypointTables.SmartScriptWaypoint => "waypoints",
        WaypointTables.ScriptWaypoint => "script_waypoint",
        _ => null,
    };

    public abstract WaypointColumns Columns(WaypointTables table);
}

[AutoRegister]
[SingleInstance]
[RequiresCore("TrinityWrath")]
internal class TrinityWaypointSchemaInfoProvider : BaseNonMasterTrinityWaypointSchemaInfoProvider
{
    public override WaypointColumns Columns(WaypointTables table) => table switch
    {
        WaypointTables.WaypointData => WaypointColumns.Orientation | WaypointColumns.MoveType |
                                       WaypointColumns.Action | WaypointColumns.ActionChance,
        WaypointTables.SmartScriptWaypoint => WaypointColumns.Orientation | WaypointColumns.Comment,
        WaypointTables.ScriptWaypoint => WaypointColumns.Comment,
        _ => WaypointColumns.None,
    };
}

[AutoRegister]
[SingleInstance]
[RequiresCore("Azeroth")]
internal class AzerothWaypointSchemaInfoProvider : BaseNonMasterTrinityWaypointSchemaInfoProvider
{
    // only waypoint_data has the speed and the curves
    public override WaypointColumns Columns(WaypointTables table) => table switch
    {
        WaypointTables.WaypointData => WaypointColumns.Orientation | WaypointColumns.MoveType |
                                       WaypointColumns.Action | WaypointColumns.ActionChance |
                                       WaypointColumns.Velocity | WaypointColumns.SmoothTransition,
        WaypointTables.SmartScriptWaypoint => WaypointColumns.Orientation | WaypointColumns.Comment,
        WaypointTables.ScriptWaypoint => WaypointColumns.Comment,
        _ => WaypointColumns.None,
    };
}

[AutoRegister]
[SingleInstance]
[RequiresCore("TrinityCata")]
internal class TrinityCataWaypointSchemaInfoProvider : BaseNonMasterTrinityWaypointSchemaInfoProvider
{
    public override WaypointColumns Columns(WaypointTables table) => table switch
    {
        WaypointTables.WaypointData => WaypointColumns.Orientation | WaypointColumns.MoveType |
                                       WaypointColumns.Action | WaypointColumns.ActionChance |
                                       WaypointColumns.Velocity | WaypointColumns.SmoothTransition,
        WaypointTables.SmartScriptWaypoint => WaypointColumns.Orientation | WaypointColumns.Comment |
                                              WaypointColumns.Velocity | WaypointColumns.SmoothTransition,
        WaypointTables.ScriptWaypoint => WaypointColumns.Comment,
        _ => WaypointColumns.None,
    };
}

[AutoRegister]
[SingleInstance]
[RequiresCore("TrinityMaster")]
internal class TrinityMasterWaypointSchemaInfoProvider : IWaypointSchemaInfoProvider
{
    public string? PathIdColumn(WaypointTables table) => table switch
    {
        WaypointTables.WaypointData => "PathId", // waypoint_path_node
        WaypointTables.SmartScriptWaypoint => "entry",
        WaypointTables.ScriptWaypoint => "entry",
        _ => null,
    };

    public uint FirstPointId(WaypointTables table) => table == WaypointTables.WaypointData ? 0u : 1u;

    public string? TableName(WaypointTables table) => table switch
    {
        WaypointTables.WaypointData => "waypoint_path", // parent table; points live in waypoint_path_node
        WaypointTables.SmartScriptWaypoint => "waypoints",
        WaypointTables.ScriptWaypoint => "script_waypoint",
        _ => null,
    };

    public WaypointColumns Columns(WaypointTables table) => table switch
    {
        // per-point: position, orientation, delay only; move type/velocity/comment moved to the
        // per-path waypoint_path header row
        WaypointTables.WaypointData => WaypointColumns.Orientation | WaypointColumns.PathHeader,
        _ => WaypointColumns.None,
    };
}

[AutoRegister]
[SingleInstance]
[RequiresCore("CMaNGOS-WoTLK", "CMaNGOS-TBC", "CMaNGOS-Classic")]
internal class MangosWaypointSchemaInfoProvider : IWaypointSchemaInfoProvider
{
    public string? PathIdColumn(WaypointTables table) => table switch
    {
        WaypointTables.MangosWaypointPath => "PathId",
        WaypointTables.MangosCreatureMovement => "Id",
        WaypointTables.MangosCreatureMovementTemplate => "Entry", // primary of the (Entry, PathId) compound key
        WaypointTables.ScriptWaypoint => "entry",
        _ => null,
    };

    public string? TableName(WaypointTables table) => table switch
    {
        WaypointTables.MangosWaypointPath => "waypoint_path",
        WaypointTables.MangosCreatureMovement => "creature_movement",
        WaypointTables.MangosCreatureMovementTemplate => "creature_movement_template",
        WaypointTables.ScriptWaypoint => "script_waypoint",
        _ => null,
    };

    public WaypointColumns Columns(WaypointTables table) => table switch
    {
        WaypointTables.MangosWaypointPath => WaypointColumns.Orientation | WaypointColumns.ScriptId |
                                             WaypointColumns.Comment | WaypointColumns.PathName,
        WaypointTables.MangosCreatureMovement => WaypointColumns.Orientation | WaypointColumns.ScriptId |
                                                 WaypointColumns.Comment,
        WaypointTables.MangosCreatureMovementTemplate => WaypointColumns.Orientation | WaypointColumns.ScriptId |
                                                         WaypointColumns.Comment,
        _ => WaypointColumns.None,
    };
}
