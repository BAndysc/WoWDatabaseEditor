using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Prism.Events;
using TheMaths;
using WDE.Common.Database;
using WDE.Common.Tasks;
using WDE.MapSpawns.Models.Solution;
using WDE.Module.Attributes;
using WDE.QueryGenerators.Base;
using WDE.SqlQueryGenerator;

namespace WDE.MapSpawns.Models.WorldPoints;

/// <summary>The full editable state of one <c>world_safe_locs</c> row plus its
/// <c>game_graveyard_zone</c> links. The UI mutates it directly and calls
/// <see cref="ISafeLocEditorService.NotifyChanged"/>.</summary>
public sealed class SafeLocData
{
    public uint Id { get; init; }
    public uint Map;
    public Vector3 Position;
    public float Orientation;
    public string Name = "";
    public readonly List<GraveyardLinkRow> Links = new();
}

public struct GraveyardLinkRow
{
    public uint GhostLoc;
    public GraveyardLinkKind Kind;
    /// <summary>0 = both teams, 67 = Horde, 469 = Alliance.</summary>
    public uint Faction;
}

/// <summary>What kind of world-point edit a mutation is, for undo coalescing: continuous gestures
/// (the per-frame transform drag, per-keystroke field typing) repeat the same kind (+ id) and
/// collapse into ONE undo action; <see cref="None"/> never coalesces.</summary>
public enum WorldPointEditKind
{
    None,
    Transform,
    PositionFields,
    Facing,
    Name,
}

/// <summary>
/// World safe locs (graveyards) editor state: all rows are loaded globally (links may cross maps),
/// the 3D module renders only the current map's. Same lifecycle as the spawn-group service -
/// per-id dirty/new/deleted tracking, pending-deleted id reservation, idempotent per-id
/// DELETE+INSERT save, and a key-only solution item per saved id handed to the session.
/// </summary>
[UniqueProvider]
public interface ISafeLocEditorService
{
    bool IsSupported { get; }
    bool HasData { get; }
    int LoadedMap { get; }
    bool AnyDirty { get; }
    /// <summary>Bumped on every state change - observers use it to invalidate caches.</summary>
    int Revision { get; }
    IReadOnlyDictionary<uint, SafeLocData> Locs { get; }
    Task LoadForMap(int mapId);
    /// <summary>Merges an off-thread load into the live state. Call once per frame on the engine thread.</summary>
    void PumpPendingLoads();
    uint CreateAt(uint map, Vector3 position, float orientation);
    /// <summary>Marks the loc dirty after direct mutation of its <see cref="SafeLocData"/>.
    /// Legacy path - edits routed through the setters below are undoable, direct mutations are not.</summary>
    void NotifyChanged(uint id);
    void DeleteLoc(uint id);

    /// <summary>Undoable edit setters - the UI mutates through these, never the raw
    /// <see cref="SafeLocData"/> fields, so every change lands on the undo stack. Continuous
    /// gestures (a drag's per-frame SetTransform, per-keystroke typing) coalesce per id.</summary>
    void SetTransform(uint id, Vector3 position, float orientation);
    void SetPosition(uint id, Vector3 position);
    void SetOrientation(uint id, float orientation);
    void SetName(uint id, string name);
    void AddLink(uint id, GraveyardLinkRow link);
    void RemoveLinkAt(uint id, int index);
    void SetLinkFaction(uint id, int index, uint faction);

    /// <summary>Undo/redo of graveyard edits. The toolbar and Ctrl+Z route here while the
    /// Graveyard tool is active.</summary>
    bool CanUndo { get; }
    bool CanRedo { get; }
    void Undo();
    void Redo();
    /// <summary>The exact SQL <see cref="Save"/> would execute right now (null = nothing dirty).
    /// Pure: no execution, no state change.</summary>
    IQuery? BuildSaveQuery();
    Task Save();
}

public class SafeLocEditorService : ISafeLocEditorService
{
    private readonly IDatabaseProvider databaseProvider;
    private readonly IMySqlExecutor mySqlExecutor;
    private readonly IMainThread mainThread;
    private readonly IEventAggregator eventAggregator;
    private readonly IQueryGenerator<IWorldSafeLoc> locGen;
    private readonly IQueryGenerator<IGraveyardLink> linkGen;

    private sealed class Loaded
    {
        public required int MapId;
        public required Dictionary<uint, SafeLocData> Locs;
    }

    private volatile Loaded? pending;

    private readonly Dictionary<uint, SafeLocData> locs = new();
    private readonly HashSet<uint> dirty = new();
    private readonly HashSet<uint> newLocs = new();
    private readonly HashSet<uint> deletedLocs = new();

    public bool IsSupported => locGen.TableName != null && linkGen.TableName != null;
    public bool HasData { get; private set; }
    public int LoadedMap { get; private set; } = -1;
    public bool AnyDirty => dirty.Count > 0;
    public int Revision { get; private set; }
    public IReadOnlyDictionary<uint, SafeLocData> Locs => locs;

    public SafeLocEditorService(IDatabaseProvider databaseProvider,
        IMySqlExecutor mySqlExecutor,
        IMainThread mainThread,
        IEventAggregator eventAggregator,
        IQueryGenerator<IWorldSafeLoc> locGen,
        IQueryGenerator<IGraveyardLink> linkGen)
    {
        this.databaseProvider = databaseProvider;
        this.mySqlExecutor = mySqlExecutor;
        this.mainThread = mainThread;
        this.eventAggregator = eventAggregator;
        this.locGen = locGen;
        this.linkGen = linkGen;
    }

    public async Task LoadForMap(int mapId)
    {
        // claim the map BEFORE the first await - the module's per-frame SyncMap compares against
        // LoadedMap, and the getters can stall behind the app cache warm-up; without this a new
        // full load is queued every frame until the first one lands (see PoolEditorService)
        LoadedMap = mapId;

        var rows = await databaseProvider.GetWorldSafeLocsAsync();
        var links = await databaseProvider.GetGraveyardLinksAsync();
        var map = new Dictionary<uint, SafeLocData>();
        if (rows != null)
        {
            foreach (var r in rows)
            {
                map[r.Id] = new SafeLocData
                {
                    Id = r.Id,
                    Map = r.Map,
                    Position = new Vector3(r.X, r.Y, r.Z),
                    Orientation = r.O,
                    Name = r.Name,
                };
            }
        }
        if (links != null)
        {
            foreach (var l in links)
            {
                if (map.TryGetValue(l.SafeLocId, out var d))
                    d.Links.Add(new GraveyardLinkRow { GhostLoc = l.GhostLoc, Kind = l.LinkKind, Faction = l.Faction });
            }
        }

        pending = new Loaded { MapId = mapId, Locs = map };
    }

    public void PumpPendingLoads()
    {
        var p = pending;
        if (p == null)
            return;
        pending = null;

        locs.Clear();
        dirty.Clear();
        newLocs.Clear();
        deletedLocs.Clear();
        history.Clear(); // load doubles as Revert - discarded edits must not stay undoable
        foreach (var (id, d) in p.Locs)
            locs[id] = d;
        LoadedMap = p.MapId;
        HasData = true;
        Revision++;
    }

    public uint CreateAt(uint map, Vector3 position, float orientation)
    {
        uint id = NextFreeId();
        var loc = new SafeLocData
        {
            Id = id,
            Map = map,
            Position = position,
            Orientation = orientation,
            Name = $"Safe loc {id}",
        };
        history.Push(new CreateAction(this, loc));
        locs[id] = loc;
        newLocs.Add(id);
        dirty.Add(id);
        Revision++;
        return id;
    }

    public void NotifyChanged(uint id)
    {
        if (!locs.ContainsKey(id))
            return;
        dirty.Add(id);
        Revision++;
    }

    public void DeleteLoc(uint id)
    {
        if (!locs.TryGetValue(id, out var loc))
            return;
        history.Push(new DeleteAction(this, loc, newLocs.Contains(id)));
        locs.Remove(id);

        if (newLocs.Remove(id))
            dirty.Remove(id); // never saved - nothing to delete in the database
        else
        {
            deletedLocs.Add(id);
            dirty.Add(id);
        }
        Revision++;
    }

    public void SetTransform(uint id, Vector3 position, float orientation)
    {
        if (!locs.TryGetValue(id, out var d))
            return;
        RecordLocEdit(WorldPointEditKind.Transform, "Move graveyard", d, position, orientation, d.Name);
        d.Position = position;
        d.Orientation = orientation;
        dirty.Add(id);
        Revision++;
    }

    public void SetPosition(uint id, Vector3 position)
    {
        if (!locs.TryGetValue(id, out var d))
            return;
        RecordLocEdit(WorldPointEditKind.PositionFields, "Move graveyard", d, position, d.Orientation, d.Name);
        d.Position = position;
        dirty.Add(id);
        Revision++;
    }

    public void SetOrientation(uint id, float orientation)
    {
        if (!locs.TryGetValue(id, out var d))
            return;
        RecordLocEdit(WorldPointEditKind.Facing, "Rotate graveyard", d, d.Position, orientation, d.Name);
        d.Orientation = orientation;
        dirty.Add(id);
        Revision++;
    }

    public void SetName(uint id, string name)
    {
        if (!locs.TryGetValue(id, out var d))
            return;
        RecordLocEdit(WorldPointEditKind.Name, "Rename graveyard", d, d.Position, d.Orientation, name);
        d.Name = name;
        dirty.Add(id);
        Revision++;
    }

    public void AddLink(uint id, GraveyardLinkRow link)
    {
        if (!locs.TryGetValue(id, out var d))
            return;
        history.Push(new LinkAction(this, id, d.Links.Count, link, added: true));
        d.Links.Add(link);
        dirty.Add(id);
        Revision++;
    }

    public void RemoveLinkAt(uint id, int index)
    {
        if (!locs.TryGetValue(id, out var d) || index < 0 || index >= d.Links.Count)
            return;
        history.Push(new LinkAction(this, id, index, d.Links[index], added: false));
        d.Links.RemoveAt(index);
        dirty.Add(id);
        Revision++;
    }

    public void SetLinkFaction(uint id, int index, uint faction)
    {
        if (!locs.TryGetValue(id, out var d) || index < 0 || index >= d.Links.Count)
            return;
        var link = d.Links[index];
        history.Push(new LinkFactionAction(this, id, index, link.Faction, faction));
        link.Faction = faction;
        d.Links[index] = link;
        dirty.Add(id);
        Revision++;
    }

    private uint NextFreeId()
    {
        uint max = 0;
        foreach (var id in locs.Keys)
            max = Math.Max(max, id);
        // pending-deleted ids stay reserved until Save applies the deletes (see spawn groups)
        foreach (var id in deletedLocs)
            max = Math.Max(max, id);
        return max + 1;
    }

    private IWorldSafeLoc Row(SafeLocData d) => new AbstractWorldSafeLoc
    {
        Id = d.Id,
        Map = d.Map,
        X = d.Position.X,
        Y = d.Position.Y,
        Z = d.Position.Z,
        O = d.Orientation,
        Name = d.Name,
    };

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
            // idempotent per-loc rewrite; a deleted loc is just the DELETEs
            Add(locGen.TryDelete(new AbstractWorldSafeLoc { Id = id }));
            Add(linkGen.TryDeleteAll(new AbstractGraveyardLink { SafeLocId = id }));

            if (deletedLocs.Contains(id) || !locs.TryGetValue(id, out var d))
                continue;

            Add(locGen.TryInsert(Row(d)));
            if (d.Links.Count > 0)
                Add(linkGen.TryBulkInsert(d.Links
                    .DistinctBy(l => (l.GhostLoc, l.Kind))
                    .Select(l => (IGraveyardLink)new AbstractGraveyardLink
                    {
                        SafeLocId = id, GhostLoc = l.GhostLoc, LinkKind = l.Kind, Faction = l.Faction,
                    }).ToList()));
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
        newLocs.Clear();
        deletedLocs.Clear();
        saveGeneration++; // undo actions recorded before this save restore as dirty again
        Revision++;
    }

    // --- undo / redo -----------------------------------------------------------------------------

    // action-based: every mutation records an action holding the touched values before (and, for
    // gesture-updatable edits, after) the change. The stack lives here - create/delete mutate the
    // dictionary and the dirty/new/deleted bookkeeping, which a row object cannot see.
    private readonly EditHistory history = new();
    private int saveGeneration;

    public bool CanUndo => history.CanUndo;
    public bool CanRedo => history.CanRedo;
    public void Undo() => history.Undo();
    public void Redo() => history.Redo();

    private void RecordLocEdit(WorldPointEditKind kind, string description, SafeLocData d,
        Vector3 position, float orientation, string name)
    {
        if (history.TryContinueGesture<LocEditAction>((int)kind, d.Id) is { } gesture)
            gesture.UpdateAfter(position, orientation, name);
        else
            history.Push(new LocEditAction(this, description, d, position, orientation, name), (int)kind, d.Id);
    }

    /// <summary>Shared bookkeeping of every graveyard action: subclasses only assign their captured
    /// data; the per-id dirty membership and the Revision bump (which rebuilds the module's point
    /// list/labels and drops a stale selection) are handled here. The redo-side dirty/generation
    /// are captured LAZILY when Undo runs - a save in between may have made the after-state the
    /// clean one; a state captured before the last save always differs from the just-saved rows,
    /// so it restores as dirty (save is an idempotent per-id rewrite - re-saving is safe).</summary>
    private abstract class SafeLocAction : IEditAction
    {
        protected readonly SafeLocEditorService service;
        protected readonly uint id;
        private readonly bool beforeDirty;
        private readonly int beforeGeneration;
        private bool afterDirty;
        private int afterGeneration;

        protected SafeLocAction(SafeLocEditorService service, uint id)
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

    private sealed class LocEditAction : SafeLocAction
    {
        private readonly string description;
        private readonly SafeLocData loc;
        private readonly Vector3 beforePosition;
        private readonly float beforeOrientation;
        private readonly string beforeName;
        private Vector3 afterPosition;
        private float afterOrientation;
        private string afterName;

        public LocEditAction(SafeLocEditorService service, string description, SafeLocData loc,
            Vector3 position, float orientation, string name) : base(service, loc.Id)
        {
            this.description = description;
            this.loc = loc;
            beforePosition = loc.Position;
            beforeOrientation = loc.Orientation;
            beforeName = loc.Name;
            afterPosition = position;
            afterOrientation = orientation;
            afterName = name;
        }

        public override string Description => description;

        public void UpdateAfter(Vector3 position, float orientation, string name)
        {
            afterPosition = position;
            afterOrientation = orientation;
            afterName = name;
        }

        protected override void ApplyBefore(bool crossedSave)
        {
            loc.Position = beforePosition;
            loc.Orientation = beforeOrientation;
            loc.Name = beforeName;
        }

        protected override void ApplyAfter(bool crossedSave)
        {
            loc.Position = afterPosition;
            loc.Orientation = afterOrientation;
            loc.Name = afterName;
        }
    }

    private sealed class LinkAction : SafeLocAction
    {
        private readonly int index;
        private readonly GraveyardLinkRow link;
        private readonly bool added;

        public LinkAction(SafeLocEditorService service, uint id, int index, GraveyardLinkRow link, bool added)
            : base(service, id)
        {
            this.index = index;
            this.link = link;
            this.added = added;
        }

        public override string Description => added ? "Add death link" : "Remove death link";

        protected override void ApplyBefore(bool crossedSave) => Apply(insert: !added);
        protected override void ApplyAfter(bool crossedSave) => Apply(insert: added);

        private void Apply(bool insert)
        {
            if (!service.locs.TryGetValue(id, out var d))
                return;
            if (insert)
                d.Links.Insert(Math.Min(index, d.Links.Count), link);
            else if (index < d.Links.Count)
                d.Links.RemoveAt(index);
        }
    }

    private sealed class LinkFactionAction : SafeLocAction
    {
        private readonly int index;
        private readonly uint before;
        private readonly uint after;

        public LinkFactionAction(SafeLocEditorService service, uint id, int index, uint before, uint after)
            : base(service, id)
        {
            this.index = index;
            this.before = before;
            this.after = after;
        }

        public override string Description => "Change link faction";

        protected override void ApplyBefore(bool crossedSave) => Apply(before);
        protected override void ApplyAfter(bool crossedSave) => Apply(after);

        private void Apply(uint faction)
        {
            if (!service.locs.TryGetValue(id, out var d) || index >= d.Links.Count)
                return;
            var link = d.Links[index];
            link.Faction = faction;
            d.Links[index] = link;
        }
    }

    private sealed class CreateAction : SafeLocAction
    {
        private readonly SafeLocData loc; // the same instance is reinserted - object identity survives

        public CreateAction(SafeLocEditorService service, SafeLocData loc) : base(service, loc.Id)
        {
            this.loc = loc;
        }

        public override string Description => "Create graveyard";

        protected override void ApplyBefore(bool crossedSave)
        {
            service.locs.Remove(id);
            service.newLocs.Remove(id);
            // the save materialized the row - removing it again needs a DELETE (the id also stays
            // reserved through deletedLocs, so NextFreeId can't recycle it)
            if (crossedSave)
                service.deletedLocs.Add(id);
        }

        protected override void ApplyAfter(bool crossedSave)
        {
            service.locs[id] = loc;
            service.deletedLocs.Remove(id);
            if (!crossedSave)
                service.newLocs.Add(id);
        }
    }

    private sealed class DeleteAction : SafeLocAction
    {
        private readonly SafeLocData loc;
        private readonly bool wasNew;

        public DeleteAction(SafeLocEditorService service, SafeLocData loc, bool wasNew) : base(service, loc.Id)
        {
            this.loc = loc;
            this.wasNew = wasNew;
        }

        public override string Description => "Delete graveyard";

        protected override void ApplyBefore(bool crossedSave)
        {
            service.locs[id] = loc;
            service.deletedLocs.Remove(id);
            if (wasNew && !crossedSave)
                service.newLocs.Add(id);
        }

        protected override void ApplyAfter(bool crossedSave)
        {
            service.locs.Remove(id);
            if (wasNew && !crossedSave)
                service.newLocs.Remove(id);
            else
                service.deletedLocs.Add(id);
        }
    }
}
