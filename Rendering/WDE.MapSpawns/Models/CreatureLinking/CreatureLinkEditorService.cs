using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using Prism.Events;
using TheMaths;
using WDE.Common.Database;
using WDE.Common.Tasks;
using WDE.MapSpawns.Models.Solution;
using WDE.MapSpawns.ViewModels;
using WDE.Module.Attributes;
using WDE.QueryGenerators.Base;
using WDE.SqlQueryGenerator;

namespace WDE.MapSpawns.Models.CreatureLinking;

/// <summary>
/// State + persistence for the creature-linking 3D tool. Loads creature_linking (guid) and
/// creature_linking_template (entry) rows for the current map, tracks edits/additions/removals, and
/// saves an idempotent per-row rewrite (DELETE by key + INSERT, a removed row is just the DELETE).
/// No dedicated solution item: like the graveyard/spell-target editors it publishes the save SQL
/// through <see cref="WorldEditQuerySave"/> so the bridge parses it against the generic
/// creature_linking / creature_linking_template table definitions into plain table session items.
/// </summary>
public class CreatureLinkEditorService : ICreatureLinkEditorService
{
    private readonly ISpawnsContainer spawnsContainer;
    private readonly IDatabaseProvider databaseProvider;
    private readonly IMySqlExecutor mySqlExecutor;
    private readonly IMainThread mainThread;
    private readonly IEventAggregator eventAggregator;
    private readonly IQueryGenerator<ICreatureLinking> guidGen;
    private readonly IQueryGenerator<ICreatureLinkingTemplate> templateGen;

    private readonly record struct TemplateKey(uint Entry, uint Map);

    // Guid/entry -> spawn index. The container's CreatureSpawnInstance set only changes on map load or
    // session add/remove (streaming in/out just flips .Creature, it never adds/removes spawn objects),
    // so the index is rebuilt ONLY when the container signals a change - not on a blind frame timer,
    // which was re-walking every spawn on the map several times a second.
    private readonly Dictionary<uint, CreatureSpawnInstance> creatureByGuid = new();
    private readonly Dictionary<uint, List<CreatureSpawnInstance>> creaturesByEntry = new();
    private volatile bool indexDirty = true;

    // links loaded off-thread land here first, merged on the engine thread.
    private readonly ConcurrentQueue<EditableCreatureLink> pendingGuid = new();
    private readonly ConcurrentQueue<EditableCreatureLinkTemplate> pendingTemplate = new();
    private volatile bool pendingReset;

    // keys present in the DB at load time - only these emit a DELETE when removed.
    private readonly HashSet<uint> originalGuids = new();
    private readonly HashSet<TemplateKey> originalTemplates = new();
    private readonly HashSet<uint> deletedGuids = new();
    private readonly HashSet<TemplateKey> deletedTemplates = new();

    public ObservableCollection<EditableCreatureLink> GuidLinks { get; } = new();
    public ObservableCollection<EditableCreatureLinkTemplate> TemplateLinks { get; } = new();

    public CreatureLinkMode Mode { get; set; } = CreatureLinkMode.Guid;
    public object? Selected { get; set; }
    public bool ToolEnabled { get; set; }
    public int LoadedMap { get; private set; } = -1;

    public bool DragActive { get; set; }
    public Vector3 DragFrom { get; set; }
    public Vector3 DragTo { get; set; }
    public bool DragSnapped { get; set; }

    public bool IsSupported => guidGen.TableName != null;
    public bool SupportsTemplateLinks => templateGen.TableName != null;

    public bool AnyDirty =>
        deletedGuids.Count > 0 || deletedTemplates.Count > 0 ||
        GuidLinks.Any(l => l.IsDirty) || TemplateLinks.Any(l => l.IsDirty);

    public CreatureLinkEditorService(ISpawnsContainer spawnsContainer,
        IDatabaseProvider databaseProvider,
        IMySqlExecutor mySqlExecutor,
        IMainThread mainThread,
        IEventAggregator eventAggregator,
        IQueryGenerator<ICreatureLinking> guidGen,
        IQueryGenerator<ICreatureLinkingTemplate> templateGen)
    {
        this.spawnsContainer = spawnsContainer;
        this.databaseProvider = databaseProvider;
        this.mySqlExecutor = mySqlExecutor;
        this.mainThread = mainThread;
        this.eventAggregator = eventAggregator;
        this.guidGen = guidGen;
        this.templateGen = templateGen;
        // the spawn set changed (map load, session add/remove) -> the index needs a rebuild
        spawnsContainer.Spawns.SourceCollectionChanged += (_, _) => indexDirty = true;
    }

    public async Task LoadForMap(int mapId)
    {
        // claim the map before the first await so the module's per-frame SyncMap doesn't re-queue
        LoadedMap = mapId;
        pendingReset = true;
        pendingGuid.Clear();
        pendingTemplate.Clear();

        // snapshot the map's creatures so guid links can be filtered to this map
        RebuildIndex();

        var guidRows = IsSupported
            ? (await databaseProvider.GetCreatureLinkingsAsync()) ?? Array.Empty<ICreatureLinking>()
            : Array.Empty<ICreatureLinking>();
        var templateRows = SupportsTemplateLinks
            ? (await databaseProvider.GetCreatureLinkingTemplatesAsync()) ?? Array.Empty<ICreatureLinkingTemplate>()
            : Array.Empty<ICreatureLinkingTemplate>();

        foreach (var row in guidRows)
        {
            // keep links whose slave spawn is on this map; the master may still be streaming in
            if (!creatureByGuid.ContainsKey(row.Guid))
                continue;
            pendingGuid.Enqueue(new EditableCreatureLink(row.Guid, row.MasterGuid, row.Flag));
        }

        foreach (var row in templateRows)
        {
            if (row.Map != (uint)mapId)
                continue;
            pendingTemplate.Enqueue(new EditableCreatureLinkTemplate(row.Entry, row.Map,
                row.MasterEntry, row.Flag, row.SearchRange));
        }
    }

    public void PumpPendingLoads()
    {
        if (pendingReset)
        {
            pendingReset = false;
            GuidLinks.Clear();
            TemplateLinks.Clear();
            Selected = null;
            originalGuids.Clear();
            originalTemplates.Clear();
            deletedGuids.Clear();
            deletedTemplates.Clear();
            // a fresh load (map change or Revert) is a new baseline - edits made against the
            // previous state must not be undoable into it
            history.Clear();
        }

        if (!pendingGuid.IsEmpty || !pendingTemplate.IsEmpty)
            AddPendingLinks();

        if (indexDirty)
            RebuildIndex();
    }

    // apart from the method which runs in every frame: the lambdas capture, and that is allocated on entry
    private void AddPendingLinks()
    {
        while (pendingGuid.TryDequeue(out var link))
        {
            if (GuidLinks.Any(x => x.Guid == link.Guid))
                continue;
            GuidLinks.Add(link);
            originalGuids.Add(link.Guid);
        }
        while (pendingTemplate.TryDequeue(out var link))
        {
            var key = new TemplateKey(link.Entry, link.Map);
            if (TemplateLinks.Any(x => x.Entry == link.Entry && x.Map == link.Map))
                continue;
            TemplateLinks.Add(link);
            originalTemplates.Add(key);
        }
    }

    // reused every traversal so FlatTreeList.GetChildren never allocates iterators (see GetChildren(List<C>))
    private readonly List<SpawnInstance> spawnsScratch = new();

    private void RebuildIndex()
    {
        indexDirty = false;
        creatureByGuid.Clear();
        foreach (var list in creaturesByEntry.Values)
            list.Clear();

        spawnsScratch.Clear();
        spawnsContainer.Spawns.GetChildren(spawnsScratch);
        foreach (var spawn in spawnsScratch)
        {
            if (spawn is not CreatureSpawnInstance creature)
                continue;
            creatureByGuid[creature.Guid] = creature;
            if (!creaturesByEntry.TryGetValue(creature.Entry, out var list))
                creaturesByEntry[creature.Entry] = list = new List<CreatureSpawnInstance>();
            list.Add(creature);
        }
    }

    /// <summary>Resolves a creature by guid. The index is authoritative while clean (it's rebuilt
    /// whenever the container's spawn set changes), so a miss only triggers a rebuild if the index is
    /// stale - never a per-call full scan for a guid that genuinely isn't on the map.</summary>
    private CreatureSpawnInstance? TryGetCreature(uint guid)
    {
        if (creatureByGuid.TryGetValue(guid, out var creature))
            return creature;
        if (!indexDirty)
            return null; // clean index -> the guid simply isn't in this map
        RebuildIndex();
        return creatureByGuid.TryGetValue(guid, out creature) ? creature : null;
    }

    private static Vector3 LivePos(SpawnInstance spawn) => spawn.WorldObject?.Position ?? spawn.Position;

    public bool TryGetCreaturePosition(uint guid, out Vector3 pos)
    {
        if (TryGetCreature(guid) is { } creature)
        {
            pos = LivePos(creature);
            return true;
        }
        pos = default;
        return false;
    }

    public bool TryGetCreatureEntry(uint guid, out uint entry)
    {
        if (TryGetCreature(guid) is { } creature)
        {
            entry = creature.Entry;
            return true;
        }
        entry = 0;
        return false;
    }

    public bool TryGetEndpoints(EditableCreatureLink link, out Vector3 slavePos, out Vector3 masterPos)
    {
        masterPos = default;
        return TryGetCreaturePosition(link.Guid, out slavePos) &&
               TryGetCreaturePosition(link.MasterGuid, out masterPos);
    }

    public void CollectTemplateArrows(EditableCreatureLinkTemplate link, List<(Vector3 slave, Vector3 master)> output)
    {
        output.Clear();
        if (!creaturesByEntry.TryGetValue(link.Entry, out var slaves) || slaves.Count == 0)
            return;
        if (!creaturesByEntry.TryGetValue(link.MasterEntry, out var masters) || masters.Count == 0)
            return;

        float rangeSq = (float)link.SearchRange * link.SearchRange;
        foreach (var slave in slaves)
        {
            var sp = LivePos(slave);
            CreatureSpawnInstance? best = null;
            float bestSq = float.MaxValue;
            foreach (var master in masters)
            {
                if (ReferenceEquals(master, slave))
                    continue;
                var mp = LivePos(master);
                float d2 = DistSq2D(sp, mp);
                if (link.SearchRange > 0 && d2 > rangeSq)
                    continue;
                if (d2 < bestSq)
                {
                    bestSq = d2;
                    best = master;
                }
            }
            if (best != null)
                output.Add((sp, LivePos(best)));
        }
    }

    private static float DistSq2D(Vector3 a, Vector3 b)
    {
        float dx = a.X - b.X, dy = a.Y - b.Y;
        return dx * dx + dy * dy;
    }

    public EditableCreatureLink? AddGuidLink(uint slaveGuid, uint masterGuid)
    {
        if (slaveGuid == masterGuid)
            return null;
        if (TryGetCreature(slaveGuid) == null || TryGetCreature(masterGuid) == null)
            return null;

        history.Push(new GuidLinkAction(this, "Add creature link", CaptureGuid(slaveGuid), CaptureSelection()));

        // re-adding a key that was removed this session cancels its pending DELETE - otherwise the
        // save's trailing delete-loop would wipe the row this INSERT just wrote
        deletedGuids.Remove(slaveGuid);

        var existing = GuidLinks.FirstOrDefault(x => x.Guid == slaveGuid);
        uint flag = existing?.Flag ?? 0;
        if (existing != null)
            GuidLinks.Remove(existing);

        var link = new EditableCreatureLink(slaveGuid, masterGuid, flag, dirty: true);
        GuidLinks.Add(link);
        Selected = link;
        return link;
    }

    public EditableCreatureLinkTemplate? AddTemplateLink(uint slaveEntry, uint map, uint masterEntry)
    {
        if (slaveEntry == masterEntry || slaveEntry == 0 || masterEntry == 0)
            return null;

        history.Push(new TemplateLinkAction(this, "Add entry link",
            CaptureTemplate(slaveEntry, map), CaptureSelection()));

        // re-adding a key removed this session cancels its pending DELETE (see AddGuidLink)
        deletedTemplates.Remove(new TemplateKey(slaveEntry, map));

        var existing = TemplateLinks.FirstOrDefault(x => x.Entry == slaveEntry && x.Map == map);
        uint flag = existing?.Flag ?? 0;
        uint range = existing?.SearchRange ?? 0;
        if (existing != null)
            TemplateLinks.Remove(existing);

        var link = new EditableCreatureLinkTemplate(slaveEntry, map, masterEntry, flag, range, dirty: true);
        TemplateLinks.Add(link);
        Selected = link;
        return link;
    }

    public void RemoveGuidLink(EditableCreatureLink link)
    {
        // a stale reference (row already removed/replaced) must not record a no-op undo step
        if (!GuidLinks.Contains(link))
            return;
        history.Push(new GuidLinkAction(this, "Remove creature link", CaptureGuid(link.Guid), CaptureSelection()));
        GuidLinks.Remove(link);
        if (originalGuids.Contains(link.Guid))
            deletedGuids.Add(link.Guid);
        if (ReferenceEquals(Selected, link))
            Selected = null;
    }

    public void RemoveTemplateLink(EditableCreatureLinkTemplate link)
    {
        if (!TemplateLinks.Contains(link))
            return;
        history.Push(new TemplateLinkAction(this, "Remove entry link",
            CaptureTemplate(link.Entry, link.Map), CaptureSelection()));
        TemplateLinks.Remove(link);
        var key = new TemplateKey(link.Entry, link.Map);
        if (originalTemplates.Contains(key))
            deletedTemplates.Add(key);
        if (ReferenceEquals(Selected, link))
            Selected = null;
    }

    public void SetLinkFlag(EditableCreatureLink link, uint flag)
    {
        if (link.Flag == flag)
            return;
        RecordGuidEdit(LinkEditKind.Flag, "Change link flag", link.Guid);
        link.SetFlag(flag);
    }

    public void SetLinkFlag(EditableCreatureLinkTemplate link, uint flag)
    {
        if (link.Flag == flag)
            return;
        RecordTemplateEdit(LinkEditKind.Flag, "Change link flag", link.Entry, link.Map);
        link.SetFlag(flag);
    }

    public void SetLinkSearchRange(EditableCreatureLinkTemplate link, uint searchRange)
    {
        if (link.SearchRange == searchRange)
            return;
        RecordTemplateEdit(LinkEditKind.SearchRange, "Change search range", link.Entry, link.Map);
        link.SetSearchRange(searchRange);
    }

    public IQuery? BuildSaveQuery()
    {
        if (!AnyDirty)
            return null;

        IMultiQuery? multi = null;
        void Add(IQuery? q)
        {
            if (q == null)
                return;
            multi ??= Queries.BeginTransaction(q.Database);
            multi.Add(q);
        }

        // guid links: idempotent per-row rewrite
        foreach (var link in GuidLinks.Where(l => l.IsDirty))
        {
            Add(guidGen.TryDelete(new AbstractCreatureLinking { Guid = link.Guid }));
            Add(guidGen.TryInsert(link));
        }
        foreach (var guid in deletedGuids)
            Add(guidGen.TryDelete(new AbstractCreatureLinking { Guid = guid }));

        // template links
        foreach (var link in TemplateLinks.Where(l => l.IsDirty))
        {
            Add(templateGen.TryDelete(new AbstractCreatureLinkingTemplate { Entry = link.Entry, Map = link.Map }));
            Add(templateGen.TryInsert(link));
        }
        foreach (var key in deletedTemplates)
            Add(templateGen.TryDelete(new AbstractCreatureLinkingTemplate { Entry = key.Entry, Map = key.Map }));

        return multi?.Close();
    }

    public async Task Save()
    {
        var query = BuildSaveQuery();
        if (query == null)
            return;

        // no dedicated solution item: the bridge parses this SQL against the generic
        // creature_linking / creature_linking_template definitions into table session items. The
        // parse must see the pre-save database (DELETE detection skips rows that don't exist), hence
        // the parse-then-execute handshake. Inert in headless hosts (nobody sets Handled).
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
        save.NotifyExecuted();

        // commit in-memory: everything currently loaded is now the DB state
        saveGeneration++; // undo snapshots captured before this save restore as dirty again
        deletedGuids.Clear();
        deletedTemplates.Clear();
        originalGuids.Clear();
        originalTemplates.Clear();
        foreach (var link in GuidLinks)
        {
            link.ClearDirty();
            originalGuids.Add(link.Guid);
        }
        foreach (var link in TemplateLinks)
        {
            link.ClearDirty();
            originalTemplates.Add(new TemplateKey(link.Entry, link.Map));
        }
    }

    // --- undo / redo -----------------------------------------------------------------------------

    /// <summary>What kind of edit a mutation is, for undo coalescing: continuous gestures (the
    /// per-keystroke search-range field) repeat the same kind (+ row key) and collapse into ONE
    /// undo step; <see cref="None"/> never coalesces (structural one-shot edits).</summary>
    private enum LinkEditKind
    {
        None,
        Flag,
        SearchRange,
    }

    // action-based: every mutation records an action holding ONE row's captured values (plus the
    // selection, which add/remove also change) before the edit; the redo-side is captured lazily
    // at first Undo. Rows keep object identity - surviving rows are mutated in place via
    // RestoreFrom, objects are only created/removed when a key (dis)appears.
    private readonly record struct GuidSlice(uint Guid, bool Present, uint MasterGuid, uint Flag,
        bool IsDirty, bool Deleted);

    private readonly record struct TemplateSlice(uint Entry, uint Map, bool Present, uint MasterEntry,
        uint Flag, uint SearchRange, bool IsDirty, bool Deleted);

    // selection is captured as a row KEY, not a reference: a restore may rebuild the row object
    private readonly record struct SelectionKey(uint? Guid, TemplateKey? Template);

    private readonly EditHistory history = new();
    private int saveGeneration;

    public bool CanUndo => history.CanUndo;
    public bool CanRedo => history.CanRedo;
    public void Undo() => history.Undo();
    public void Redo() => history.Redo();

    // entries are never 0 (AddTemplateLink rejects them), so packed template keys can't collide
    // with plain guid keys
    private static long PackTemplateKey(uint entry, uint map) => ((long)entry << 32) | map;

    private void RecordGuidEdit(LinkEditKind kind, string description, uint guid)
    {
        // typing/clicking the same row's field within the window keeps mutating the live state;
        // the redo-side is captured lazily at undo time, so nothing needs updating here
        if (history.TryContinueGesture<GuidLinkAction>((int)kind, guid) is not null)
            return;
        history.Push(new GuidLinkAction(this, description, CaptureGuid(guid), CaptureSelection()), (int)kind, guid);
    }

    private void RecordTemplateEdit(LinkEditKind kind, string description, uint entry, uint map)
    {
        long key = PackTemplateKey(entry, map);
        if (history.TryContinueGesture<TemplateLinkAction>((int)kind, key) is not null)
            return;
        history.Push(new TemplateLinkAction(this, description, CaptureTemplate(entry, map), CaptureSelection()), (int)kind, key);
    }

    private GuidSlice CaptureGuid(uint guid)
    {
        var l = GuidLinks.FirstOrDefault(x => x.Guid == guid);
        return l == null
            ? new GuidSlice(guid, false, 0, 0, false, deletedGuids.Contains(guid))
            : new GuidSlice(guid, true, l.MasterGuid, l.Flag, l.IsDirty, deletedGuids.Contains(guid));
    }

    private TemplateSlice CaptureTemplate(uint entry, uint map)
    {
        var l = TemplateLinks.FirstOrDefault(x => x.Entry == entry && x.Map == map);
        return l == null
            ? new TemplateSlice(entry, map, false, 0, 0, 0, false, deletedTemplates.Contains(new TemplateKey(entry, map)))
            : new TemplateSlice(entry, map, true, l.MasterEntry, l.Flag, l.SearchRange, l.IsDirty,
                deletedTemplates.Contains(new TemplateKey(entry, map)));
    }

    private SelectionKey CaptureSelection() => new(
        (Selected as EditableCreatureLink)?.Guid,
        Selected is EditableCreatureLinkTemplate t ? new TemplateKey(t.Entry, t.Map) : null);

    private void ApplySelection(SelectionKey key)
    {
        if (key.Guid is { } guid)
            Selected = GuidLinks.FirstOrDefault(x => x.Guid == guid);
        else if (key.Template is { } template)
            Selected = TemplateLinks.FirstOrDefault(x => x.Entry == template.Entry && x.Map == template.Map);
        else
            Selected = null;
    }

    private void RestoreGuid(GuidSlice s, bool crossedSave)
    {
        var existing = GuidLinks.FirstOrDefault(x => x.Guid == s.Guid);
        if (!s.Present)
        {
            if (existing != null)
                GuidLinks.Remove(existing);
            // across a save the row lives in the DB (original* was re-seeded), so its absence must
            // emit a DELETE; within the generation the captured marker is already right
            if (crossedSave ? originalGuids.Contains(s.Guid) : s.Deleted)
                deletedGuids.Add(s.Guid);
            else
                deletedGuids.Remove(s.Guid);
            return;
        }

        if (existing == null)
        {
            // a resurrected row is only guaranteed to still be in the DB within the same
            // generation; across a save it may have been deleted, so it must re-INSERT
            GuidLinks.Add(new EditableCreatureLink(s.Guid, s.MasterGuid, s.Flag,
                dirty: s.IsDirty || crossedSave));
        }
        else
        {
            bool differs = existing.MasterGuid != s.MasterGuid || existing.Flag != s.Flag;
            existing.RestoreFrom(s.MasterGuid, s.Flag,
                s.IsDirty || (crossedSave && (differs || existing.IsDirty)));
        }
        deletedGuids.Remove(s.Guid); // a present row is never pending-delete
    }

    private void RestoreTemplate(TemplateSlice s, bool crossedSave)
    {
        var key = new TemplateKey(s.Entry, s.Map);
        var existing = TemplateLinks.FirstOrDefault(x => x.Entry == s.Entry && x.Map == s.Map);
        if (!s.Present)
        {
            if (existing != null)
                TemplateLinks.Remove(existing);
            if (crossedSave ? originalTemplates.Contains(key) : s.Deleted)
                deletedTemplates.Add(key);
            else
                deletedTemplates.Remove(key);
            return;
        }

        if (existing == null)
        {
            TemplateLinks.Add(new EditableCreatureLinkTemplate(s.Entry, s.Map, s.MasterEntry,
                s.Flag, s.SearchRange, dirty: s.IsDirty || crossedSave));
        }
        else
        {
            bool differs = existing.MasterEntry != s.MasterEntry || existing.Flag != s.Flag ||
                           existing.SearchRange != s.SearchRange;
            existing.RestoreFrom(s.MasterEntry, s.Flag, s.SearchRange,
                s.IsDirty || (crossedSave && (differs || existing.IsDirty)));
        }
        deletedTemplates.Remove(key);
    }

    private sealed class GuidLinkAction : IEditAction
    {
        private readonly CreatureLinkEditorService service;
        private readonly string description;
        private readonly GuidSlice before;
        private readonly SelectionKey selectionBefore;
        private GuidSlice after;
        private SelectionKey selectionAfter;
        private bool afterCaptured;
        private readonly int beforeGeneration;
        private int afterGeneration;

        public GuidLinkAction(CreatureLinkEditorService service, string description,
            in GuidSlice before, in SelectionKey selectionBefore)
        {
            this.service = service;
            this.description = description;
            this.before = before;
            this.selectionBefore = selectionBefore;
            beforeGeneration = service.saveGeneration;
        }

        public string Description => description;

        public void Undo()
        {
            if (!afterCaptured)
            {
                after = service.CaptureGuid(before.Guid);
                selectionAfter = service.CaptureSelection();
                afterGeneration = service.saveGeneration;
                afterCaptured = true;
            }
            service.RestoreGuid(before, beforeGeneration != service.saveGeneration);
            service.ApplySelection(selectionBefore);
        }

        public void Redo()
        {
            service.RestoreGuid(after, afterGeneration != service.saveGeneration);
            service.ApplySelection(selectionAfter);
        }
    }

    private sealed class TemplateLinkAction : IEditAction
    {
        private readonly CreatureLinkEditorService service;
        private readonly string description;
        private readonly TemplateSlice before;
        private readonly SelectionKey selectionBefore;
        private TemplateSlice after;
        private SelectionKey selectionAfter;
        private bool afterCaptured;
        private readonly int beforeGeneration;
        private int afterGeneration;

        public TemplateLinkAction(CreatureLinkEditorService service, string description,
            in TemplateSlice before, in SelectionKey selectionBefore)
        {
            this.service = service;
            this.description = description;
            this.before = before;
            this.selectionBefore = selectionBefore;
            beforeGeneration = service.saveGeneration;
        }

        public string Description => description;

        public void Undo()
        {
            if (!afterCaptured)
            {
                after = service.CaptureTemplate(before.Entry, before.Map);
                selectionAfter = service.CaptureSelection();
                afterGeneration = service.saveGeneration;
                afterCaptured = true;
            }
            service.RestoreTemplate(before, beforeGeneration != service.saveGeneration);
            service.ApplySelection(selectionBefore);
        }

        public void Redo()
        {
            service.RestoreTemplate(after, afterGeneration != service.saveGeneration);
            service.ApplySelection(selectionAfter);
        }
    }
}
