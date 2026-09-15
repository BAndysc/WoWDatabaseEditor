using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Prism.Events;
using TheMaths;
using WDE.Common.Database;
using WDE.Common.Parameters;
using WDE.Common.Tasks;
using WDE.MapSpawns.Models.Solution;
using WDE.Module.Attributes;
using WDE.QueryGenerators.Base;
using WDE.SqlQueryGenerator;

namespace WDE.MapSpawns.Models.WorldPoints;

/// <summary>One editable <c>spell_target_position</c> row - the destination of a spell with the
/// TARGET_LOCATION_DATABASE (17) implicit target. Keyed by spell id: one destination per spell.</summary>
public sealed class SpellTargetData
{
    public uint SpellId { get; init; }
    public uint Map;
    public Vector3 Position;
    public float Orientation;
}

[UniqueProvider]
public interface ISpellTargetEditorService
{
    bool IsSupported { get; }
    bool HasData { get; }
    int LoadedMap { get; }
    bool AnyDirty { get; }
    int Revision { get; }
    IReadOnlyDictionary<uint, SpellTargetData> Positions { get; }
    Task LoadForMap(int mapId);
    void PumpPendingLoads();
    /// <summary>Spell id -> name, snapshotted from the app-side spell store at load time
    /// (the game thread must not call app services directly).</summary>
    string? GetSpellName(uint spellId);
    /// <summary>Creates (or returns the existing) row for the spell - the table allows exactly one
    /// destination per spell. Returns whether a new row was created.</summary>
    bool CreateForSpell(uint spellId, uint map, Vector3 position, float orientation);
    /// <summary>Marks the row dirty after direct mutation. Legacy path - edits routed through the
    /// setters below are undoable, direct mutations are not.</summary>
    void NotifyChanged(uint spellId);
    void DeletePosition(uint spellId);

    /// <summary>Undoable edit setters - the UI mutates through these, never the raw
    /// <see cref="SpellTargetData"/> fields, so every change lands on the undo stack. Continuous
    /// gestures (a drag's per-frame SetTransform, per-keystroke typing) coalesce per spell id.</summary>
    void SetTransform(uint spellId, Vector3 position, float orientation);
    void SetPosition(uint spellId, Vector3 position);
    void SetOrientation(uint spellId, float orientation);

    /// <summary>Undo/redo of spell target edits. The toolbar and Ctrl+Z route here while the
    /// Spell targets tool is active.</summary>
    bool CanUndo { get; }
    bool CanRedo { get; }
    void Undo();
    void Redo();
    /// <summary>The exact SQL <see cref="Save"/> would execute right now (null = nothing dirty).
    /// Pure: no execution, no state change.</summary>
    IQuery? BuildSaveQuery();
    Task Save();
}

public class SpellTargetEditorService : ISpellTargetEditorService
{
    private readonly IDatabaseProvider databaseProvider;
    private readonly IMySqlExecutor mySqlExecutor;
    private readonly IMainThread mainThread;
    private readonly IEventAggregator eventAggregator;
    private readonly IParameterFactory parameterFactory;
    private readonly IQueryGenerator<ISpellTargetPosition> positionGen;

    private sealed class Loaded
    {
        public required int MapId;
        public required Dictionary<uint, SpellTargetData> Positions;
        public required Dictionary<uint, string> SpellNames;
    }

    private volatile Loaded? pending;

    private readonly Dictionary<uint, SpellTargetData> positions = new();
    private readonly Dictionary<uint, string> spellNames = new();
    private readonly HashSet<uint> dirty = new();
    private readonly HashSet<uint> newRows = new();
    private readonly HashSet<uint> deletedRows = new();

    public bool IsSupported => positionGen.TableName != null;
    public bool HasData { get; private set; }
    public int LoadedMap { get; private set; } = -1;
    public bool AnyDirty => dirty.Count > 0;
    public int Revision { get; private set; }
    public IReadOnlyDictionary<uint, SpellTargetData> Positions => positions;

    public SpellTargetEditorService(IDatabaseProvider databaseProvider,
        IMySqlExecutor mySqlExecutor,
        IMainThread mainThread,
        IEventAggregator eventAggregator,
        IParameterFactory parameterFactory,
        IQueryGenerator<ISpellTargetPosition> positionGen)
    {
        this.databaseProvider = databaseProvider;
        this.mySqlExecutor = mySqlExecutor;
        this.mainThread = mainThread;
        this.eventAggregator = eventAggregator;
        this.parameterFactory = parameterFactory;
        this.positionGen = positionGen;
    }

    public async Task LoadForMap(int mapId)
    {
        // claim the map BEFORE the first await - the module's per-frame SyncMap compares against
        // LoadedMap, and the getters can stall behind the app cache warm-up; without this a new
        // full load is queued every frame until the first one lands (see PoolEditorService)
        LoadedMap = mapId;

        var rows = await databaseProvider.GetSpellTargetPositionsAsync();
        var map = new Dictionary<uint, SpellTargetData>();
        if (rows != null)
        {
            foreach (var r in rows)
            {
                map[r.SpellId] = new SpellTargetData
                {
                    SpellId = r.SpellId,
                    Map = r.Map,
                    Position = new Vector3(r.X, r.Y, r.Z),
                    Orientation = r.O,
                };
            }
        }

        // spell names live in the app-side parameter store - snapshot them on the main thread
        var names = await mainThread.Schedule(() =>
        {
            var result = new Dictionary<uint, string>();
            var spellParameter = parameterFactory.Factory("SpellParameter");
            if (spellParameter.Items is { } items)
            {
                foreach (var (key, option) in items)
                {
                    if (key >= 0)
                        result[(uint)key] = option.Name;
                }
            }
            return result;
        });

        pending = new Loaded { MapId = mapId, Positions = map, SpellNames = names };
    }

    public void PumpPendingLoads()
    {
        var p = pending;
        if (p == null)
            return;
        pending = null;

        positions.Clear();
        spellNames.Clear();
        dirty.Clear();
        newRows.Clear();
        deletedRows.Clear();
        history.Clear(); // load doubles as Revert - discarded edits must not stay undoable
        foreach (var (id, d) in p.Positions)
            positions[id] = d;
        foreach (var (id, name) in p.SpellNames)
            spellNames[id] = name;
        LoadedMap = p.MapId;
        HasData = true;
        Revision++;
    }

    public string? GetSpellName(uint spellId) =>
        spellNames.TryGetValue(spellId, out var name) ? name : null;

    public bool CreateForSpell(uint spellId, uint map, Vector3 position, float orientation)
    {
        if (positions.ContainsKey(spellId))
            return false;

        var row = new SpellTargetData
        {
            SpellId = spellId,
            Map = map,
            Position = position,
            Orientation = orientation,
        };
        history.Push(new CreateAction(this, row, wasPendingDeleted: deletedRows.Contains(spellId)));
        deletedRows.Remove(spellId); // re-creating a pending-deleted spell id = plain rewrite
        positions[spellId] = row;
        newRows.Add(spellId);
        dirty.Add(spellId);
        Revision++;
        return true;
    }

    public void NotifyChanged(uint spellId)
    {
        if (!positions.ContainsKey(spellId))
            return;
        dirty.Add(spellId);
        Revision++;
    }

    public void DeletePosition(uint spellId)
    {
        if (!positions.TryGetValue(spellId, out var row))
            return;
        history.Push(new DeleteAction(this, row, newRows.Contains(spellId)));
        positions.Remove(spellId);

        if (newRows.Remove(spellId))
            dirty.Remove(spellId); // never saved - nothing to delete in the database
        else
        {
            deletedRows.Add(spellId);
            dirty.Add(spellId);
        }
        Revision++;
    }

    public void SetTransform(uint spellId, Vector3 position, float orientation)
    {
        if (!positions.TryGetValue(spellId, out var d))
            return;
        RecordEdit(WorldPointEditKind.Transform, "Move spell target", d, position, orientation);
        d.Position = position;
        d.Orientation = orientation;
        dirty.Add(spellId);
        Revision++;
    }

    public void SetPosition(uint spellId, Vector3 position)
    {
        if (!positions.TryGetValue(spellId, out var d))
            return;
        RecordEdit(WorldPointEditKind.PositionFields, "Move spell target", d, position, d.Orientation);
        d.Position = position;
        dirty.Add(spellId);
        Revision++;
    }

    public void SetOrientation(uint spellId, float orientation)
    {
        if (!positions.TryGetValue(spellId, out var d))
            return;
        RecordEdit(WorldPointEditKind.Facing, "Rotate spell target", d, d.Position, orientation);
        d.Orientation = orientation;
        dirty.Add(spellId);
        Revision++;
    }

    public IQuery? BuildSaveQuery()
    {
        if (dirty.Count == 0)
            return null;

        IMultiQuery? multi = null;
        void Add(IQuery? q)
        {
            if (q == null)
                return;
            multi ??= Queries.BeginTransaction(q.Database);
            multi.Add(q);
        }

        foreach (var id in dirty)
        {
            // idempotent per-spell rewrite; a deleted row is just the DELETE
            Add(positionGen.TryDelete(new AbstractSpellTargetPosition { SpellId = id }));

            if (deletedRows.Contains(id) || !positions.TryGetValue(id, out var d))
                continue;

            Add(positionGen.TryInsert(new AbstractSpellTargetPosition
            {
                SpellId = d.SpellId,
                Map = d.Map,
                X = d.Position.X,
                Y = d.Position.Y,
                Z = d.Position.Z,
                O = d.Orientation,
            }));
        }

        return multi?.Close();
    }

    public async Task Save()
    {
        var query = BuildSaveQuery();
        if (query == null)
            return;

        // no dedicated solution item: the bridge parses this SQL against the generic table
        // definitions into plain table solution items. Parsing MUST see the pre-save database
        // (DELETE detection skips rows that don't exist), hence the parse-then-execute handshake.
        var save = new WorldEditQuerySave(query.QueryString);
        eventAggregator.GetEvent<WorldEditQuerySavingEvent>().Publish(save);
        if (save.Handled)
            await save.Parsed;

        try
        {
            await mainThread.Schedule(async () =>
            {
                await mySqlExecutor.ExecuteSql(query);
                return true;
            });
        }
        catch
        {
            save.NotifyExecutionFailed();
            throw;
        }
        save.NotifyExecuted(); // the bridge now pushes the parsed items into the session

        dirty.Clear();
        newRows.Clear();
        deletedRows.Clear();
        saveGeneration++; // undo actions recorded before this save restore as dirty again
        Revision++;
    }

    // --- undo / redo -----------------------------------------------------------------------------

    // action-based, mirroring SafeLocEditorService (same lifecycle, simpler rows - see there for
    // the dirty/save-generation reasoning)
    private readonly EditHistory history = new();
    private int saveGeneration;

    public bool CanUndo => history.CanUndo;
    public bool CanRedo => history.CanRedo;
    public void Undo() => history.Undo();
    public void Redo() => history.Redo();

    private void RecordEdit(WorldPointEditKind kind, string description, SpellTargetData d,
        Vector3 position, float orientation)
    {
        if (history.TryContinueGesture<PositionEditAction>((int)kind, d.SpellId) is { } gesture)
            gesture.UpdateAfter(position, orientation);
        else
            history.Push(new PositionEditAction(this, description, d, position, orientation), (int)kind, d.SpellId);
    }

    private abstract class SpellTargetAction : IEditAction
    {
        protected readonly SpellTargetEditorService service;
        protected readonly uint id;
        private readonly bool beforeDirty;
        private readonly int beforeGeneration;
        private bool afterDirty;
        private int afterGeneration;

        protected SpellTargetAction(SpellTargetEditorService service, uint id)
        {
            this.service = service;
            this.id = id;
            beforeDirty = service.dirty.Contains(id);
            beforeGeneration = service.saveGeneration;
        }

        public abstract string Description { get; }
        protected abstract void ApplyBefore(bool crossedSave);
        protected abstract void ApplyAfter(bool crossedSave);

        public void Undo()
        {
            afterDirty = service.dirty.Contains(id);
            afterGeneration = service.saveGeneration;
            bool crossedSave = beforeGeneration != service.saveGeneration;
            ApplyBefore(crossedSave);
            SetDirty(beforeDirty || crossedSave);
            service.Revision++;
        }

        public void Redo()
        {
            bool crossedSave = afterGeneration != service.saveGeneration;
            ApplyAfter(crossedSave);
            SetDirty(afterDirty || crossedSave);
            service.Revision++;
        }

        private void SetDirty(bool value)
        {
            if (value)
                service.dirty.Add(id); // for an absent row this is the pending DELETE
            else
                service.dirty.Remove(id);
        }
    }

    private sealed class PositionEditAction : SpellTargetAction
    {
        private readonly string description;
        private readonly SpellTargetData row;
        private readonly Vector3 beforePosition;
        private readonly float beforeOrientation;
        private Vector3 afterPosition;
        private float afterOrientation;

        public PositionEditAction(SpellTargetEditorService service, string description, SpellTargetData row,
            Vector3 position, float orientation) : base(service, row.SpellId)
        {
            this.description = description;
            this.row = row;
            beforePosition = row.Position;
            beforeOrientation = row.Orientation;
            afterPosition = position;
            afterOrientation = orientation;
        }

        public override string Description => description;

        public void UpdateAfter(Vector3 position, float orientation)
        {
            afterPosition = position;
            afterOrientation = orientation;
        }

        protected override void ApplyBefore(bool crossedSave)
        {
            row.Position = beforePosition;
            row.Orientation = beforeOrientation;
        }

        protected override void ApplyAfter(bool crossedSave)
        {
            row.Position = afterPosition;
            row.Orientation = afterOrientation;
        }
    }

    private sealed class CreateAction : SpellTargetAction
    {
        private readonly SpellTargetData row; // the same instance is reinserted - identity survives
        private readonly bool wasPendingDeleted;

        public CreateAction(SpellTargetEditorService service, SpellTargetData row, bool wasPendingDeleted)
            : base(service, row.SpellId)
        {
            this.row = row;
            this.wasPendingDeleted = wasPendingDeleted;
        }

        public override string Description => "Add spell target";

        protected override void ApplyBefore(bool crossedSave)
        {
            service.positions.Remove(id);
            service.newRows.Remove(id);
            // creating over a pending-deleted id swallowed the delete marker - put it back; a
            // create the save already materialized needs the DELETE too
            if (wasPendingDeleted || crossedSave)
                service.deletedRows.Add(id);
        }

        protected override void ApplyAfter(bool crossedSave)
        {
            service.deletedRows.Remove(id);
            service.positions[id] = row;
            if (!crossedSave)
                service.newRows.Add(id);
        }
    }

    private sealed class DeleteAction : SpellTargetAction
    {
        private readonly SpellTargetData row;
        private readonly bool wasNew;

        public DeleteAction(SpellTargetEditorService service, SpellTargetData row, bool wasNew)
            : base(service, row.SpellId)
        {
            this.row = row;
            this.wasNew = wasNew;
        }

        public override string Description => "Delete spell target";

        protected override void ApplyBefore(bool crossedSave)
        {
            service.positions[id] = row;
            service.deletedRows.Remove(id);
            if (wasNew && !crossedSave)
                service.newRows.Add(id);
        }

        protected override void ApplyAfter(bool crossedSave)
        {
            service.positions.Remove(id);
            if (wasNew && !crossedSave)
                service.newRows.Remove(id);
            else
                service.deletedRows.Add(id);
        }
    }
}
