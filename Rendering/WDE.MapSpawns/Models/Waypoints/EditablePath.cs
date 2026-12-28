using WDE.Common.Database;
using WDE.QueryGenerators.Base;
using TheMaths;

namespace WDE.MapSpawns.Models.Waypoints;

/// <summary>What kind of edit a mutation is, for undo coalescing: continuous gestures (a per-frame
/// point drag, per-keystroke field typing) repeat the same kind (+ index) and collapse into ONE
/// undo step; <see cref="None"/> never coalesces (structural one-shot edits).</summary>
public enum PathEditKind
{
    None,
    MovePoint,
    PointFields,
    Header,
    PathName,
}

/// <summary>
/// One loaded waypoint path being edited. Holds the points as <see cref="UniversalWaypoint"/>
/// (the format-agnostic representation) plus dirty state. <see cref="Version"/> is bumped on any
/// geometry change so the renderer can skip work when nothing moved.
/// Every mutation records an action (the touched values before/after the change) on an
/// <see cref="EditHistory"/> for undo/redo; continuous gestures coalesce into one action whose
/// after-value tracks the latest edit, see <see cref="PathEditKind"/>.
/// </summary>
public sealed class EditablePath
{
    public WaypointSource Source { get; }

    /// <summary>Path id, or the creature guid for <see cref="WaypointSource.MangosCreatureMovement"/>.
    /// For the compound-keyed <see cref="WaypointSource.MangosCreatureMovementTemplate"/> this is the
    /// creature entry (the secondary component is <see cref="Key2"/>).</summary>
    public uint Key { get; }

    /// <summary>The secondary key component for compound-keyed sources (the PathId of
    /// <see cref="WaypointSource.MangosCreatureMovementTemplate"/>); 0 for every single-key source.</summary>
    public uint Key2 { get; }

    /// <summary>Non-zero when auto-loaded for a selected creature (its guid), so it can be auto-unloaded.</summary>
    public uint AutoLoadedFromCreatureGuid { get; }

    public List<UniversalWaypoint> Points { get; } = new();

    /// <summary>Path-level metadata for sources that have a per-path header row (TC master's
    /// waypoint_path: MoveType/Flags/Velocity/Comment). Null when the source has none. Set at load
    /// time via <see cref="SetHeaderLoaded"/> (not dirtying); edits go through <see cref="UpdateHeader"/>.</summary>
    public WaypointPathHeader? Header { get; private set; }

    /// <summary>Path-level display name for sources with a name row (CMaNGOS waypoint_path_name).
    /// Null = the source has none / no row and never touched; "" = the user cleared it (Save
    /// removes the row).</summary>
    public string? PathName { get; private set; }

    /// <summary>Gives the path to its creature, a part of the next save. Null = the creature has it, or there is none.</summary>
    public WDE.SqlQueryGenerator.IQuery? AttachQuery { get; set; }

    public void SetHeaderLoaded(WaypointPathHeader header) => Header = header;

    public void UpdateHeader(WaypointPathHeader header)
    {
        if (history.TryContinueGesture<HeaderAction>((int)PathEditKind.Header, 0) is { } gesture)
            gesture.UpdateAfter(header);
        else
            history.Push(new HeaderAction(this, Header, header), (int)PathEditKind.Header, 0);
        Header = header;
        MarkDirty();
    }

    public void SetPathNameLoaded(string? name) => PathName = name;

    public void UpdatePathName(string? name)
    {
        if (history.TryContinueGesture<PathNameAction>((int)PathEditKind.PathName, 0) is { } gesture)
            gesture.UpdateAfter(name);
        else
            history.Push(new PathNameAction(this, PathName, name), (int)PathEditKind.PathName, 0);
        PathName = name;
        MarkDirty();
    }

    public bool IsDirty { get; private set; }
    public int Version { get; private set; }

    /// <summary>Set once the path has been unloaded, so a still-queued pending load for it (see
    /// <see cref="WaypointEditorService.PumpPendingLoads"/>) doesn't resurrect it.</summary>
    public bool Unloaded { get; private set; }

    public void MarkUnloaded() => Unloaded = true;

    private readonly IWaypointSchemaInfoProvider? schema;
    private readonly uint firstPointId;

    // compound-keyed sources read as "entry X / path Y", single-key sources as "#key"
    private string KeyLabel => Source.UsesSecondaryKey() ? $"entry {Key} / path {Key2}" : $"#{Key}";

    public string DisplayName => AutoLoadedFromCreatureGuid != 0
        ? $"{Source.ToName(schema)} {KeyLabel} (creature {AutoLoadedFromCreatureGuid})"
        : $"{Source.ToName(schema)} {KeyLabel}";

    public EditablePath(WaypointSource source, uint key, IEnumerable<UniversalWaypoint>? points,
        uint autoLoadedFromCreatureGuid = 0, IWaypointSchemaInfoProvider? schema = null, uint key2 = 0)
    {
        Source = source;
        Key = key;
        Key2 = key2;
        AutoLoadedFromCreatureGuid = autoLoadedFromCreatureGuid;
        this.schema = schema;
        if (points != null)
            Points.AddRange(points);
        firstPointId = Points.Count > 0 ? Points[0].PointId : schema?.FirstPointId(source.ToFlag()) ?? 1;
        Reindex();
    }

    public void MarkDirty()
    {
        IsDirty = true;
        Version++;
    }

    public void ClearDirty()
    {
        IsDirty = false;
        saveGeneration++; // undo snapshots captured before this save restore as dirty again
    }

    /// <summary>Reassigns sequential PointIds. They begin as before: scripts have the ids of the points.</summary>
    public void Reindex()
    {
        for (int i = 0; i < Points.Count; ++i)
        {
            var p = Points[i];
            p.PointId = firstPointId + (uint)i;
            p.PathId = Key;
            p.PathId2 = Key2;
            Points[i] = p;
        }
    }

    public void SetPosition(int index, Vector3 pos)
    {
        if (index < 0 || index >= Points.Count)
            return;
        var p = Points[index];
        p.X = pos.X;
        p.Y = pos.Y;
        p.Z = pos.Z;
        RecordPointEdit(PathEditKind.MovePoint, "Move point", index, p);
        Points[index] = p;
        MarkDirty();
    }

    /// <summary>Replaces a point's full row (the inspector's field edits). Coalesces per point, so
    /// typing in a field is one undo step.</summary>
    public void UpdatePoint(int index, in UniversalWaypoint point)
    {
        if (index < 0 || index >= Points.Count)
            return;
        RecordPointEdit(PathEditKind.PointFields, "Edit point", index, point);
        Points[index] = point;
        MarkDirty();
    }

    public int Append(Vector3 pos)
    {
        var point = new UniversalWaypoint { PathId = Key, PathId2 = Key2, X = pos.X, Y = pos.Y, Z = pos.Z };
        history.Push(new InsertPointAction(this, "Add point", Points.Count, point));
        Points.Add(point);
        Reindex();
        MarkDirty();
        return Points.Count - 1;
    }

    /// <summary>Inserts a new point at <paramref name="index"/> (i.e. before the current point there).</summary>
    public void InsertAt(int index, Vector3 pos)
    {
        index = Math.Clamp(index, 0, Points.Count);
        var point = new UniversalWaypoint { PathId = Key, PathId2 = Key2, X = pos.X, Y = pos.Y, Z = pos.Z };
        history.Push(new InsertPointAction(this, "Insert point", index, point));
        Points.Insert(index, point);
        Reindex();
        MarkDirty();
    }

    public void RemoveAt(int index)
    {
        if (index < 0 || index >= Points.Count)
            return;
        history.Push(new RemovePointAction(this, index, Points[index]));
        Points.RemoveAt(index);
        Reindex();
        MarkDirty();
    }

    /// <summary>Replaces ALL points (path import) as one undoable edit.</summary>
    public void ReplaceAllPoints(IReadOnlyList<UniversalWaypoint> points)
    {
        history.Push(new ReplaceAllPointsAction(this, Points.ToArray(), points.ToArray()));
        Points.Clear();
        Points.AddRange(points);
        Reindex();
        MarkDirty();
    }

    // --- undo / redo -----------------------------------------------------------------------------

    // action-based: every mutation records an action holding the touched values before (and, for
    // gesture-updatable edits, after) the change - undo/redo apply them back by plain assignment.
    private readonly EditHistory history = new();
    private int saveGeneration;

    public bool CanUndo => history.CanUndo;
    public bool CanRedo => history.CanRedo;

    public bool Undo() => history.Undo();
    public bool Redo() => history.Redo();

    /// <summary>Records a single-point edit; the same kind+index within the coalesce window updates
    /// the open action's after-value instead (a drag or a typing burst = one undo step, and the
    /// coalesced path allocates nothing).</summary>
    private void RecordPointEdit(PathEditKind kind, string description, int index, in UniversalWaypoint after)
    {
        if (history.TryContinueGesture<ReplacePointAction>((int)kind, index) is { } gesture)
            gesture.UpdateAfter(after);
        else
            history.Push(new ReplacePointAction(this, description, index, Points[index], after), (int)kind, index);
    }

    /// <summary>Every path action's shared bookkeeping: subclasses only assign their captured data;
    /// the dirty flag and renderer Version are handled here. The redo-side dirty/generation are
    /// captured LAZILY when Undo runs - between the edit and the undo a save may have made the
    /// after-state the clean one.</summary>
    private abstract class PathAction : IEditAction
    {
        protected readonly EditablePath path;
        private readonly bool beforeDirty;
        private readonly int beforeGeneration;
        private bool afterDirty;
        private int afterGeneration;

        protected PathAction(EditablePath path)
        {
            this.path = path;
            beforeDirty = path.IsDirty;
            beforeGeneration = path.saveGeneration;
        }

        public abstract string Description { get; }
        protected abstract void ApplyBefore();
        protected abstract void ApplyAfter();

        public void Undo()
        {
            afterDirty = path.IsDirty;
            afterGeneration = path.saveGeneration;
            ApplyBefore();
            // a state captured before the last save always differs from the just-saved DB rows
            path.IsDirty = beforeDirty || beforeGeneration != path.saveGeneration;
            path.Version++;
        }

        public void Redo()
        {
            ApplyAfter();
            path.IsDirty = afterDirty || afterGeneration != path.saveGeneration;
            path.Version++;
        }
    }

    private sealed class ReplacePointAction : PathAction
    {
        private readonly string description;
        private readonly int index;
        private readonly UniversalWaypoint before;
        private UniversalWaypoint after;

        public ReplacePointAction(EditablePath path, string description, int index,
            in UniversalWaypoint before, in UniversalWaypoint after) : base(path)
        {
            this.description = description;
            this.index = index;
            this.before = before;
            this.after = after;
        }

        public override string Description => description;

        public void UpdateAfter(in UniversalWaypoint value) => after = value;

        protected override void ApplyBefore()
        {
            if (index < path.Points.Count)
                path.Points[index] = before;
        }

        protected override void ApplyAfter()
        {
            if (index < path.Points.Count)
                path.Points[index] = after;
        }
    }

    private sealed class InsertPointAction : PathAction
    {
        private readonly string description;
        private readonly int index;
        private readonly UniversalWaypoint point;

        public InsertPointAction(EditablePath path, string description, int index, in UniversalWaypoint point)
            : base(path)
        {
            this.description = description;
            this.index = index;
            this.point = point;
        }

        public override string Description => description;

        protected override void ApplyBefore()
        {
            if (index < path.Points.Count)
            {
                path.Points.RemoveAt(index);
                path.Reindex();
            }
        }

        protected override void ApplyAfter()
        {
            path.Points.Insert(Math.Min(index, path.Points.Count), point);
            path.Reindex();
        }
    }

    private sealed class RemovePointAction : PathAction
    {
        private readonly int index;
        private readonly UniversalWaypoint point;

        public RemovePointAction(EditablePath path, int index, in UniversalWaypoint point) : base(path)
        {
            this.index = index;
            this.point = point;
        }

        public override string Description => "Remove point";

        protected override void ApplyBefore()
        {
            path.Points.Insert(Math.Min(index, path.Points.Count), point);
            path.Reindex();
        }

        protected override void ApplyAfter()
        {
            if (index < path.Points.Count)
            {
                path.Points.RemoveAt(index);
                path.Reindex();
            }
        }
    }

    private sealed class ReplaceAllPointsAction : PathAction
    {
        private readonly UniversalWaypoint[] before;
        private readonly UniversalWaypoint[] after;

        public ReplaceAllPointsAction(EditablePath path, UniversalWaypoint[] before, UniversalWaypoint[] after)
            : base(path)
        {
            this.before = before;
            this.after = after;
        }

        public override string Description => "Replace path points";

        protected override void ApplyBefore() => Apply(before);
        protected override void ApplyAfter() => Apply(after);

        private void Apply(UniversalWaypoint[] points)
        {
            path.Points.Clear();
            path.Points.AddRange(points);
            path.Reindex();
        }
    }

    private sealed class HeaderAction : PathAction
    {
        private readonly WaypointPathHeader? before;
        private WaypointPathHeader? after;

        public HeaderAction(EditablePath path, WaypointPathHeader? before, WaypointPathHeader? after) : base(path)
        {
            this.before = before;
            this.after = after;
        }

        public override string Description => "Edit path settings";

        public void UpdateAfter(WaypointPathHeader? value) => after = value;

        protected override void ApplyBefore() => path.Header = before;
        protected override void ApplyAfter() => path.Header = after;
    }

    private sealed class PathNameAction : PathAction
    {
        private readonly string? before;
        private string? after;

        public PathNameAction(EditablePath path, string? before, string? after) : base(path)
        {
            this.before = before;
            this.after = after;
        }

        public override string Description => "Rename path";

        public void UpdateAfter(string? value) => after = value;

        protected override void ApplyBefore() => path.PathName = before;
        protected override void ApplyAfter() => path.PathName = after;
    }
}
