using WDE.Common.CoreVersion;
using WDE.Common.Database;
using WDE.Module.Attributes;
using WDE.QueryGenerators.Models;
using WDE.SqlQueryGenerator;

namespace WDE.QueryGenerators.Base;

/// <summary>
/// Per-core "how is a waypoint path attached to a creature spawn": resolution, path id allocation and
/// the attach/detach SQL. One implementation is registered per core family ([RequiresCore]); cores
/// without creature-attached paths register none, and the editors hide the feature. This keeps ALL
/// core-specific knowledge (table/column names, id conventions) out of the editor code.
/// </summary>
[NonUniqueProvider]
public interface ICreaturePathAttachmentProvider
{
    /// <summary>The waypoint table family the attached paths live in (the editor maps it to its
    /// waypoint source).</summary>
    WaypointTables PathTable { get; }

    /// <summary>The path key currently attached to the creature, or null when it has none. Trinity:
    /// the addon path id. Mangos (guid-keyed creature_movement): the guid, but only when the
    /// creature's MovementType is a waypoint type — otherwise it "has" no path (an idle-movement
    /// creature with an empty table must read as unattached, not as an empty path).</summary>
    uint? ResolveAttachedPathId(uint creatureGuid, IBaseCreatureAddon? addon, MovementType movementType);

    /// <summary>The movement of a creature which goes back the same way at the end of its path. When it is
    /// <see cref="MovementType.Waypoint"/>, the core knows only loops: the points of the way back have to be in the path.</summary>
    MovementType BackAndForth => MovementType.Waypoint;

    /// <summary>The movement of a creature which goes round without a stop, all in one spline. <see cref="MovementType.Waypoint"/>
    /// when the core has no other one for it.</summary>
    /// <param name="flies">or swims</param>
    MovementType ClosedSpline(bool flies) => MovementType.Waypoint;

    /// <summary>The keys for new paths of this creature, see <see cref="CreaturePathIds.FindPathId"/>.</summary>
    PathIdRange PathIdsOf(uint creatureGuid);

    /// <summary>SQL attaching the path to the creature and enabling waypoint movement. Must be
    /// idempotent (it also runs when opening an already-attached path for editing). Used only in
    /// headless hosts — the full editor uses <see cref="AttachFields"/> instead.</summary>
    IQuery Attach(uint creatureGuid, uint pathId, MovementType movement = MovementType.Waypoint);

    /// <summary>SQL detaching the creature from the path (movement back to idle). Must be idempotent.
    /// Used only in headless hosts — the full editor uses <see cref="DetachFields"/> instead.</summary>
    IQuery Detach(uint creatureGuid, uint pathId);

    /// <summary>The attachment expressed as creature-table document field updates — column names as
    /// the table editor sees them ("column", or "foreign_table.column" for columns flattened from a
    /// foreign table like creature_addon). The full editor applies these to its hosted creature
    /// document, so the attachment is save/undo/SESSION first-class instead of raw live SQL.</summary>
    IReadOnlyList<(string column, long value)> AttachFields(uint pathId, MovementType movement = MovementType.Waypoint);

    /// <summary>Field updates detaching the path (see <see cref="AttachFields"/>).</summary>
    IReadOnlyList<(string column, long value)> DetachFields();

    /// <summary>The table family of a path which belongs to the creature entry, not to one spawn. Such a path is used by
    /// every spawn without an own one, so it is for entries with a single spawn.</summary>
    WaypointTables EntryPathTable { get; }

    /// <summary>The keys for new paths of the entry, see <see cref="CreaturePathIds.FindEntryPathId"/>.</summary>
    PathIdRange EntryPathIdsOf(uint entry);

    /// <summary>True when creature_template_addon has the id of the path, false when the entry itself is the key.</summary>
    bool EntryPathNeedsAddon { get; }

    /// <summary>SQL only for the waypoint movement of the spawn: it has no value for the entry in any core.</summary>
    IQuery EnableMovement(uint creatureGuid, MovementType movement = MovementType.Waypoint);

    /// <summary>SQL which lets one spawn run from the moment it spawns, for cores whose paths don't tell it. A spawn which has settings
    /// of that kind keeps them.</summary>
    /// <returns>null = the core has no such setting, or doesn't need it</returns>
    IQuery? RunFromSpawn(uint creatureGuid) => null;

    /// <summary>The same as document fields, see <see cref="AttachFields"/>.</summary>
    IReadOnlyList<(string column, long value)> EnableMovementFields();

    /// <summary>What <c>creature_template_addon</c> needs for a path of the entry, see <see cref="EntryPathNeedsAddon"/>.</summary>
    /// <param name="entry">of the creature</param>
    /// <param name="current">null = there is no row</param>
    /// <param name="pathId">of the path</param>
    /// <param name="movement">of the creatures</param>
    CreatureAddonUpdate EntryAddon(uint entry, ICreatureTemplateAddon? current, uint pathId, MovementType movement) =>
        new() { Key = entry, IsTemplate = true, RowExists = current != null, PathId = pathId };
}
