using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Numerics; // Rendering projects get this via lib3d.props; this project doesn't import it
using System.Threading.Tasks;
using Prism.Events;
using Prism.Ioc;
using TheMaths;
using WDE.Common;
using WDE.Common.Database;
using WDE.Common.Events;
using WDE.Common.Managers;
using WDE.Common.Services;
using WDE.Common.Services.IdGenerator;
using WDE.Common.Services.MessageBox;
using WDE.Common.Sessions;
using WDE.Common.Utils;
using WDE.DatabaseEditors.Data.Interfaces;
using WDE.DatabaseEditors.Data.Structs;
using WDE.DatabaseEditors.Loaders;
using WDE.DatabaseEditors.Models;
using WDE.DatabaseEditors.Solution;
using WDE.DatabaseEditors.ViewModels.SingleRow;
using WDE.MapSpawns.Models;
using WDE.MapSpawns.Models.Phases;
using WDE.QueryGenerators.Base;
using WDE.MapSpawns.Models.Solution;
using WDE.Module.Attributes;

namespace WDE.MapSpawns.Bridge;

/// <summary>
/// The full-editor answer to the game-side <see cref="IWorldSpawnEditService"/> facade. It hosts two
/// hidden <see cref="SingleRowDbTableEditorViewModel"/> documents (creature + gameobject) purely as a
/// SQL / session / query engine, and translates the request events (spawn / delete / move / save-undo)
/// into document mutations. It keeps its own unified undo stack across both documents (structural
/// row add/remove is not tracked by the document's own History), and publishes the resulting pending
/// state back to the game via <see cref="WorldSpawnEditStateChangedEvent"/>.
///
/// NOTE on coordinates: <see cref="SpawnCreateRequest.Position"/> / <see cref="SpawnMoveRequest.Position"/>
/// are expected already in DB (server) space; converting from engine space is the game side's job (it
/// owns the coordinate utilities), the bridge only persists what it is given.
/// </summary>
[AutoRegister]
[SingleInstance]
public class WorldSpawnEditBridge
{
    private readonly IContainerProvider containerProvider;
    private readonly IEventAggregator eventAggregator;
    private readonly ITableDefinitionProvider definitionProvider;
    private readonly IDatabaseTableModelGenerator modelGenerator;
    private readonly IIdGeneratorService idGenerator;
    private readonly ISessionService sessionService;
    private readonly IStatusBar statusBar;
    private readonly IMessageBoxService messageBoxService;
    private readonly Lazy<ITableEditorPickerService> tableEditorPicker;
    private readonly Lazy<ILootService> lootService;
    private readonly Lazy<WDE.Common.Services.QueryParser.IQueryParserService> queryParser;
    private readonly Lazy<IDatabaseTableDataProvider> tableDataProvider;
    private readonly Lazy<WDE.DatabaseEditors.Services.ITableOpenService> tableOpenService;
    private readonly Lazy<WDE.Common.Managers.IWindowManager> windowManager;
    private readonly Lazy<WDE.Common.Managers.IDocumentManager> documentManager;
    private readonly Lazy<WDE.Common.Solution.ISolutionItemEditorRegistry> editorRegistry;
    private readonly Dictionary<SpawnEntryKey, WDE.Common.Managers.IAbstractWindowView> templateWindows = new();
    private readonly WDE.Common.Tasks.IMainThread uiThread;

    private bool activated;
    private bool saveInProgress; // UI-thread only (all handlers arrive on the UI thread)
    private int revision;
    private int saveCounter;
    private IReadOnlyList<SpawnRef> lastSaveDeleted = Array.Empty<SpawnRef>();

    // per-table hosted document (key: isCreature). null value = table unsupported by the active core.
    private readonly Dictionary<bool, SingleRowDbTableEditorViewModel?> docs = new();
    private readonly Dictionary<bool, Task<SingleRowDbTableEditorViewModel?>> docLoads = new();

    // reusable synthetic (existInDatabase) entities for existing rows we delete/move but never loaded.
    private readonly Dictionary<SpawnRef, DatabaseEntity> syntheticRows = new();

    private readonly HashSet<SpawnRef> pendingDeletes = new();
    private readonly List<PendingSpawn> newSpawns = new();
    // pending transform overrides of EXISTING db spawns (session-created ones mirror through
    // newSpawns instead) - published so the game repositions live instances on undo/redo
    private readonly Dictionary<SpawnRef, PendingMove> pendingMoves = new();

    private readonly List<EditOp> undoStack = new();
    private readonly List<EditOp> redoStack = new();

    private readonly ISpawnPhaseProvider? phaseProvider;

    private sealed class EditOp
    {
        /// <summary>Sets columns which are in none of the published lists (deletes, moves, new spawns).</summary>
        public bool SetsFields { get; init; }
        public required string Description;
        public required Action Redo;
        public required Action Undo;
    }

    public WorldSpawnEditBridge(IContainerProvider containerProvider,
        IEventAggregator eventAggregator,
        ITableDefinitionProvider definitionProvider,
        IDatabaseTableModelGenerator modelGenerator,
        IIdGeneratorService idGenerator,
        ISessionService sessionService,
        IStatusBar statusBar,
        IMessageBoxService messageBoxService,
        Lazy<ITableEditorPickerService> tableEditorPicker,
        Lazy<ILootService> lootService,
        Lazy<WDE.Common.Services.QueryParser.IQueryParserService> queryParser,
        Lazy<IDatabaseTableDataProvider> tableDataProvider,
        Lazy<WDE.DatabaseEditors.Services.ITableOpenService> tableOpenService,
        WDE.Common.Tasks.IMainThread uiThread,
        Lazy<WDE.Common.Managers.IWindowManager> windowManager,
        Lazy<WDE.Common.Managers.IDocumentManager> documentManager,
        Lazy<WDE.Common.Solution.ISolutionItemEditorRegistry> editorRegistry,
        IEnumerable<ISpawnPhaseProvider> phaseProviders)
    {
        phaseProvider = phaseProviders.FirstOrDefault();
        this.windowManager = windowManager;
        this.documentManager = documentManager;
        this.editorRegistry = editorRegistry;
        this.uiThread = uiThread;
        this.containerProvider = containerProvider;
        this.eventAggregator = eventAggregator;
        this.definitionProvider = definitionProvider;
        this.modelGenerator = modelGenerator;
        this.idGenerator = idGenerator;
        this.sessionService = sessionService;
        this.statusBar = statusBar;
        this.messageBoxService = messageBoxService;
        this.tableEditorPicker = tableEditorPicker;
        this.lootService = lootService;
        this.queryParser = queryParser;
        this.tableDataProvider = tableDataProvider;
        this.tableOpenService = tableOpenService;
    }

    public void Activate()
    {
        if (activated)
            return;
        activated = true;

        // all handlers arrive on the Avalonia UI thread - this is what lets us drive the document VMs
        // safely (they assume the main thread) without manual marshalling inside each mutation.
        eventAggregator.GetEvent<SpawnCreateRequestedEvent>()
            .Subscribe(r => Run(() => OnCreate(r)), ThreadOption.UIThread, true);
        eventAggregator.GetEvent<SpawnDuplicateRequestedEvent>()
            .Subscribe(r => Run(() => OnDuplicate(r)), ThreadOption.UIThread, true);
        eventAggregator.GetEvent<SpawnDeleteToggleRequestedEvent>()
            .Subscribe(r => Run(() => OnToggleDelete(r)), ThreadOption.UIThread, true);
        eventAggregator.GetEvent<SpawnMoveRequestedEvent>()
            .Subscribe(r => Run(() => OnMove(r)), ThreadOption.UIThread, true);
        eventAggregator.GetEvent<SpawnFieldsUpdateRequestedEvent>()
            .Subscribe(r => Run(() => OnFieldsUpdate(r)), ThreadOption.UIThread, true);
        eventAggregator.GetEvent<SpawnsDuplicateRequestedEvent>()
            .Subscribe(r => Run(() => OnDuplicateMany(r)), ThreadOption.UIThread, true);
        eventAggregator.GetEvent<SpawnPhaseUpdateRequestedEvent>()
            .Subscribe(r => Run(() => OnPhaseUpdate(r)), ThreadOption.UIThread, true);
        eventAggregator.GetEvent<OpenPhaseAreaEditorEvent>()
            .Subscribe(area => Run(() => OnOpenPhaseAreaEditor(area)), ThreadOption.UIThread, true);
        eventAggregator.GetEvent<WorldEditCommandRequestedEvent>()
            .Subscribe(c => Run(() => OnCommand(c)), ThreadOption.UIThread, true);
        // the game client asks for the current state when it comes online (startup ordering fix)
        eventAggregator.GetEvent<WorldSpawnEditStateRequestedEvent>()
            .Subscribe(PublishState, ThreadOption.UIThread, true);
        // formation / spawn-group editors publish a delta solution item after each live save; merge it
        // into the session's cumulative item so those edits are session-first-class too
        eventAggregator.GetEvent<FormationsSavedEvent>()
            .Subscribe(d => Run(() => OnFormationsSaved(d)), ThreadOption.UIThread, true);
        eventAggregator.GetEvent<SpawnGroupsSavedEvent>()
            .Subscribe(d => Run(() => OnSpawnGroupsSaved(d)), ThreadOption.UIThread, true);
        eventAggregator.GetEvent<PoolsSavedEvent>()
            .Subscribe(d => Run(() => OnPoolsSaved(d)), ThreadOption.UIThread, true);
        eventAggregator.GetEvent<WaypointsSavedEvent>()
            .Subscribe(d => Run(() => OnWaypointsSaved(d)), ThreadOption.UIThread, true);
        // PublisherThread ON PURPOSE: Handled must be stamped synchronously during Publish so the
        // publishing editor knows to await the parse; the parse itself hops to the UI thread
        eventAggregator.GetEvent<WorldEditQuerySavingEvent>()
            .Subscribe(OnWorldEditQuerySaving, ThreadOption.PublisherThread, true);
        eventAggregator.GetEvent<OpenSpellAreaEditorEvent>()
            .Subscribe(r => Run(() => OnOpenSpellAreaEditor(r)), ThreadOption.UIThread, true);
        eventAggregator.GetEvent<OpenTemplateEditorEvent>()
            .Subscribe(r => Run(() => OnOpenTemplateEditor(r)), ThreadOption.UIThread, true);
        eventAggregator.GetEvent<OpenGossipMenuEditorEvent>()
            .Subscribe(id => Run(() => OnOpenGossipMenuEditor(id)), ThreadOption.UIThread, true);
        eventAggregator.GetEvent<OpenLootEditorEvent>()
            .Subscribe(r => Run(() => OnOpenLootEditor(r)), ThreadOption.UIThread, true);
        eventAggregator.GetEvent<OpenSpawnRelatedTableEvent>()
            .Subscribe(r => Run(() => OnOpenSpawnRelatedTable(r)), ThreadOption.UIThread, true);
        eventAggregator.GetEvent<WorldEditGenerateQueryRequestedEvent>()
            .Subscribe(r => Run(() => OnGenerateQuery(r)), ThreadOption.UIThread, true);

        PublishState(); // Available = true
    }

    private void Run(Func<Task> action) => action().ListenErrors();

    // --- request handlers ------------------------------------------------------------------------

    private async Task OnCreate(SpawnCreateRequest r)
    {
        USAGE.Count("3d_action", ("action", "spawn_create"));
        Console.WriteLine($"[SpawnBridge] create request: {(r.IsCreature ? "creature" : "gameobject")} {r.Entry} at {r.Position}");
        var doc = await EnsureDoc(r.IsCreature);
        if (doc == null)
        {
            Notify(NotificationType.Error, $"Can't spawn: no {(r.IsCreature ? "creature" : "gameobject")} table definition for this core");
            return;
        }

        // modal on not-configured / exhausted range (a status-bar toast is too easy to miss)
        var maybeGuid = await idGenerator.GetNextOrShowError(
            r.IsCreature ? new CreatureGuidIdType { Entry = r.Entry } : (IIdType)new GameObjectGuidIdType { Entry = r.Entry },
            messageBoxService);
        if (maybeGuid is not { } longGuid)
            return;
        var guid = (uint)longGuid;

        var definition = definitionProvider.GetDefinitionByTableName(WorldTable(r.IsCreature))!;
        // real-keyed row right away (the guid is final - it was just allocated), NOT a phantom row:
        // phantoms get re-keyed ("materialized") on save, which changes the row's identity mid-session.
        // ExistInDatabase stays false = "session-created": save INSERTs it (DELETE+INSERT, idempotent),
        // and if it is deleted later, the DELETE runs live but is omitted from the exported query.
        var entity = modelGenerator.CreateEmptyEntity(definition, new DatabaseKey((long)guid), false);
        TrySetLong(entity, "guid", guid); // both creature and gameobject spawn tables key on `guid`
        TrySetLong(entity, "id", r.Entry);
        TrySetLong(entity, "map", (uint)r.Map);
        ApplyTransform(entity, r.IsCreature, r.Position.X, r.Position.Y, r.Position.Z, r.Orientation, r.Rotation);
        SetPhaseOfNewRow(entity, r.Phase);

        var spawn = new PendingSpawn(r.IsCreature, r.Entry, guid, r.Map, r.Position, r.Orientation, r.Select);
        int index = doc.Entities.Count;

        ApplyOp(new EditOp
        {
            Description = "Spawn",
            Redo = () =>
            {
                doc.ForceInsertEntity(entity, Math.Min(index, doc.Entities.Count));
                newSpawns.Add(spawn);
            },
            Undo = () =>
            {
                if (doc.Entities.Contains(entity))
                    doc.ForceRemoveEntity(entity);
                newSpawns.Remove(spawn);
            }
        });
        Notify(NotificationType.Success, $"Spawned {(r.IsCreature ? "creature" : "gameobject")} {r.Entry} (guid {guid}) - Save to persist");
    }

    private async Task OnDuplicate(SpawnDuplicateRequest r)
    {
        USAGE.Count("3d_action", ("action", "spawn_duplicate"));
        if (await CreateDuplicate(r) is not { } duplicate)
            return;
        ApplyDuplicates(new[] { duplicate }, "Duplicate spawn");
        Notify(NotificationType.Success,
            $"Duplicated {(r.IsCreature ? "creature" : "gameobject")} {r.SourceGuid} -> guid {duplicate.spawn.Guid}{(duplicate.sourceFound ? "" : " (source row not found - fields not copied)")} - Save to persist");
    }

    private async Task OnDuplicateMany(SpawnsDuplicateRequest r)
    {
        USAGE.Count("3d_action", ("action", "spawns_duplicate"));
        var duplicates = new List<(SingleRowDbTableEditorViewModel doc, DatabaseEntity entity, PendingSpawn spawn, bool sourceFound)>();
        foreach (var request in r.Spawns)
        {
            // no guid (or no editor): it would be the same error for each of the others
            if (await CreateDuplicate(request) is not { } duplicate)
                break;
            duplicates.Add(duplicate);
        }
        if (duplicates.Count == 0)
            return;
        ApplyDuplicates(duplicates, r.Description);
        Notify(duplicates.Count == r.Spawns.Count ? NotificationType.Success : NotificationType.Error,
            $"Duplicated {duplicates.Count} of {r.Spawns.Count} spawns - Save to persist");
    }

    private void ApplyDuplicates(IReadOnlyList<(SingleRowDbTableEditorViewModel doc, DatabaseEntity entity, PendingSpawn spawn, bool sourceFound)> duplicates, string description)
    {
        ApplyOp(new EditOp
        {
            Description = description,
            Redo = () =>
            {
                foreach (var (doc, entity, spawn, _) in duplicates)
                {
                    doc.ForceInsertEntity(entity, doc.Entities.Count);
                    newSpawns.Add(spawn);
                }
            },
            Undo = () =>
            {
                foreach (var (doc, entity, spawn, _) in duplicates)
                {
                    if (doc.Entities.Contains(entity))
                        doc.ForceRemoveEntity(entity);
                    newSpawns.Remove(spawn);
                }
            }
        });
    }

    private async Task<(SingleRowDbTableEditorViewModel doc, DatabaseEntity entity, PendingSpawn spawn, bool sourceFound)?> CreateDuplicate(SpawnDuplicateRequest r)
    {
        var doc = await EnsureDoc(r.IsCreature);
        if (doc == null)
        {
            Notify(NotificationType.Error, $"Can't duplicate: no {(r.IsCreature ? "creature" : "gameobject")} table definition for this core");
            return null;
        }

        var maybeGuid = await idGenerator.GetNextOrShowError(
            r.IsCreature ? new CreatureGuidIdType { Entry = r.Entry } : (IIdType)new GameObjectGuidIdType { Entry = r.Entry },
            messageBoxService);
        if (maybeGuid is not { } longGuid)
            return null;
        var guid = (uint)longGuid;

        // clone the source's FULL row (respawn time, flags, flattened addon columns...) - that is the
        // whole point of Duplicate over "place the same entry". Prefer the fresh DB row; a row hosted
        // in the doc is either that same row (touched earlier) or an EMPTY synthetic, so it is only
        // the fallback for duplicating a spawn created this session (not in the DB yet).
        var table = WorldTable(r.IsCreature);
        DatabaseEntity? source = null;
        try
        {
            var data = await tableDataProvider.Value.Load(table, null, null, null, new[] { new DatabaseKey((long)r.SourceGuid) });
            source = data?.Entities.Count > 0 ? data.Entities[0] : null;
        }
        catch (Exception e)
        {
            LOG.LogError(e, "Failed to load spawn {Guid} for duplication", r.SourceGuid);
        }
        source ??= FindRowByGuid(doc, r.SourceGuid);

        DatabaseEntity entity;
        if (source != null)
            entity = source.Clone(new DatabaseKey((long)guid), existInDatabase: false); // session-created: save INSERTs it
        else
        {
            // source row unavailable - still duplicate as a plain new spawn of the same entry
            var definition = definitionProvider.GetDefinitionByTableName(table)!;
            entity = modelGenerator.CreateEmptyEntity(definition, new DatabaseKey((long)guid), false);
        }

        TrySetLong(entity, "guid", guid);
        TrySetLong(entity, "id", r.Entry);
        TrySetLong(entity, "map", (uint)r.Map);
        ApplyTransform(entity, r.IsCreature, r.Position.X, r.Position.Y, r.Position.Z, r.Orientation);
        SetPhaseOfNewRow(entity, r.Phase);

        var spawn = new PendingSpawn(r.IsCreature, r.Entry, guid, r.Map, r.Position, r.Orientation);
        return (doc, entity, spawn, source != null);
    }

    private async Task OnToggleDelete(SpawnEditRef r)
    {
        USAGE.Count("3d_action", ("action", "spawn_delete_toggle"));
        var doc = await EnsureDoc(r.IsCreature);
        if (doc == null)
            return;

        var key = new SpawnRef(r.IsCreature, r.Guid);

        // toggling a spawn we created (still unsaved this session) removes its row entirely: the
        // export then contains nothing for it (self-created delete keys are export-omitted), while
        // the live save still runs a (harmless, idempotent) DELETE in case an earlier save inserted it.
        var newSpawn = newSpawns.FirstOrDefault(s => s.IsCreature == r.IsCreature && s.Guid == r.Guid);
        if (newSpawn.Guid == r.Guid && newSpawn.IsCreature == r.IsCreature)
        {
            var row = FindRowByGuid(doc, r.Guid);
            if (row != null)
            {
                int idx = doc.Entities.IndexOf(row);
                ApplyOp(new EditOp
                {
                    Description = "Delete new spawn",
                    Redo = () => { if (doc.Entities.Contains(row)) doc.ForceRemoveEntity(row); newSpawns.Remove(newSpawn); },
                    Undo = () => { doc.ForceInsertEntity(row, Math.Min(idx, doc.Entities.Count)); newSpawns.Add(newSpawn); }
                });
                return;
            }
        }

        // reuse the row already tracking this guid (materialized new spawn / earlier move) — a second
        // row with the same key would duplicate statements in the generated SQL
        var entity = FindRowByGuid(doc, r.Guid) ?? GetOrCreateSyntheticRow(r.IsCreature, r.Guid);
        bool wasPending = pendingDeletes.Contains(key);

        ApplyOp(new EditOp
        {
            Description = wasPending ? "Restore spawn" : "Delete spawn",
            Redo = () => SetDeleted(doc, entity, key, deleted: !wasPending),
            Undo = () => SetDeleted(doc, entity, key, deleted: wasPending)
        });
    }

    private async Task OnMove(SpawnMoveRequest r)
    {
        USAGE.Count("3d_action", ("action", "spawn_move"));
        var doc = await EnsureDoc(r.IsCreature);
        if (doc == null)
            return;

        // reuse the row already tracking this guid (session-created spawn or synthetic row from an
        // earlier move) so repeated edits coalesce into it.
        var entity = FindRowByGuid(doc, r.Guid) ?? GetOrCreateSyntheticRow(r.IsCreature, r.Guid);
        bool needsInsert = !doc.Entities.Contains(entity);

        // capture the previous transform for undo (gameobjects: the full rotation0-3 quaternion,
        // so undoing a gizmo tilt restores it exactly)
        float px = GetFloat(entity, "position_x"), py = GetFloat(entity, "position_y"),
              pz = GetFloat(entity, "position_z"), po = GetFloat(entity, "orientation");
        Quaternion? previousRotation = r.IsCreature
            ? null
            : new Quaternion(GetFloat(entity, "rotation0"), GetFloat(entity, "rotation1"),
                GetFloat(entity, "rotation2"), GetFloat(entity, "rotation3"));

        // the exact previous state of the transform cells, including "never set": a synthetic row of an existing
        // db spawn starts with untouched cells and it has to get back to that on undo. Writing the default (0)
        // values back instead marks them as modified, the generated sql then moves the spawn to 0,0,0
        var previousCells = CaptureCells(entity, TransformColumns);

        // for existing db rows the published PendingMoves entry is what makes the game reposition
        // the live instance on undo/redo; undoing the FIRST move removes the key entirely - the
        // game then restores from its own backing data (the synthetic doc row holds no real
        // transform to restore from)
        var key = new SpawnRef(r.IsCreature, r.Guid);
        bool isNewSpawn = newSpawns.Any(s => s.IsCreature == r.IsCreature && s.Guid == r.Guid);
        bool hadPendingMove = pendingMoves.TryGetValue(key, out var previousMove);

        ApplyOp(new EditOp
        {
            Description = "Move spawn",
            Redo = () =>
            {
                if (needsInsert && !doc.Entities.Contains(entity))
                    doc.ForceInsertEntity(entity, doc.Entities.Count);
                ApplyTransform(entity, r.IsCreature, r.Position.X, r.Position.Y, r.Position.Z, r.Orientation, r.Rotation);
                UpdateNewSpawnTransform(r.IsCreature, r.Guid, r.Position, r.Orientation);
                if (!isNewSpawn)
                    pendingMoves[key] = new PendingMove(r.Position, r.Orientation, r.Rotation);
            },
            Undo = () =>
            {
                RestoreCells(entity, previousCells);
                DiscardPlaceholderUpdates(doc, entity);
                UpdateNewSpawnTransform(r.IsCreature, r.Guid, new Vector3(px, py, pz), po);
                if (!isNewSpawn)
                {
                    if (hadPendingMove)
                        pendingMoves[key] = previousMove;
                    else
                        pendingMoves.Remove(key);
                }
            }
        });
    }

    // the formation / spawn-group / waypoint editors publish KEY-ONLY solution items after each live
    // save (keyed by their natural key: leader guid / group id / source+path key). Upserting is just
    // UpdateQuery: the item's SQL provider re-reads the current DB state (which the live save just
    // wrote) and the session finds-or-adds the entry by item equality. No-ops without an active session.

    private async Task OnFormationsSaved(IReadOnlyList<FormationsSolutionItem> items)
    {
        USAGE.Count("3d_action", ("action", "formations_save"));
        foreach (var item in items)
            await sessionService.UpdateQuery((WDE.Common.ISolutionItem)item);
    }

    private async Task OnSpawnGroupsSaved(IReadOnlyList<SpawnGroupsSolutionItem> items)
    {
        USAGE.Count("3d_action", ("action", "spawn_groups_save"));
        foreach (var item in items)
            await sessionService.UpdateQuery((WDE.Common.ISolutionItem)item);
    }

    private async Task OnPoolsSaved(IReadOnlyList<PoolsSolutionItem> items)
    {
        USAGE.Count("3d_action", ("action", "pools_save"));
        foreach (var item in items)
            await sessionService.UpdateQuery((WDE.Common.ISolutionItem)item);
    }

    private async Task OnWaypointsSaved(WaypointsSolutionItem item)
    {
        USAGE.Count("3d_action", ("action", "waypoints_save"));
        await sessionService.UpdateQuery((WDE.Common.ISolutionItem)item);
    }

    /// <summary>A 3D editor with no dedicated solution item (graveyards, spell target positions)
    /// is about to run a live save. The query parser resolves the statements against the GENERIC
    /// table definitions into plain table solution items - the session tracks them exactly as if
    /// the rows had been edited in the table editors themselves. Ordering matters twice over:
    /// the parse runs BEFORE the SQL executes (DELETE detection only records rows that exist),
    /// and the session update runs AFTER (UpdateQuery re-reads the just-written DB rows).
    /// Runs on the publisher's (game) thread - only stamps Handled, then hops to the UI thread.</summary>
    private void OnWorldEditQuerySaving(WorldEditQuerySave save)
    {
        save.Handled = true;
        uiThread.Dispatch(() => ProcessWorldEditSave(save).ListenErrors());
    }

    // which 3D tool saved, from the tables it writes (a category, never the content)
    private static string WorldEditSaveKind(string query)
    {
        if (query.Contains("creature_linking", StringComparison.OrdinalIgnoreCase))
            return "creature_linking_save";
        if (query.Contains("areatrigger", StringComparison.OrdinalIgnoreCase))
            return "area_triggers_save";
        if (query.Contains("spell_target_position", StringComparison.OrdinalIgnoreCase))
            return "spell_targets_save";
        if (query.Contains("graveyard", StringComparison.OrdinalIgnoreCase) || query.Contains("world_safe_locs", StringComparison.OrdinalIgnoreCase))
            return "graveyards_save";
        return "other_world_edit_save";
    }

    private async Task ProcessWorldEditSave(WorldEditQuerySave save)
    {
        USAGE.Count("3d_action", ("action", WorldEditSaveKind(save.Query)));
        IList<WDE.Common.ISolutionItem> items = Array.Empty<WDE.Common.ISolutionItem>();
        try
        {
            IList<string> errors;
            (items, errors) = await queryParser.Value.GenerateItemsForQuery(save.Query);
            foreach (var error in errors)
                statusBar.PublishNotification(new PlainNotification(NotificationType.Warning, $"3D edit session tracking: {error}"));
        }
        finally
        {
            save.NotifyParsed(); // never leave the awaiting editor hanging, even on a parse error
        }

        try
        {
            await save.Executed;
        }
        catch (OperationCanceledException)
        {
            return; // the save failed - nothing was written, nothing to record
        }

        foreach (var item in items)
            await sessionService.UpdateQuery(item);
    }

    /// <summary>Opens the generic spell_area table editor filtered to the area under the 3D camera
    /// and its parent zone (the core matches spell_area.area on either).</summary>
    private async Task OnOpenSpellAreaEditor(OpenSpellAreaEditorRequest r)
    {
        var table = DatabaseTable.WorldTable("spell_area");
        var definition = definitionProvider.GetDefinitionByTableName(table);
        if (definition == null)
        {
            statusBar.PublishNotification(new PlainNotification(NotificationType.Warning,
                "No spell_area editor definition for the current core"));
            return;
        }

        // spell_area is a multi record table keyed by the area in every core: such a table is opened by its key,
        // a raw sql condition is supported only by the single row editors (ShowTable asserts otherwise)
        if (definition.RecordMode != RecordMode.SingleRow)
        {
            await tableEditorPicker.Value.ShowTable(table, null, new DatabaseKey(r.AreaId));
            return;
        }

        string condition = r.ZoneId > 0 && r.ZoneId != r.AreaId
            ? $"`area` IN ({r.AreaId}, {r.ZoneId})"
            : $"`area` = {r.AreaId}";
        await tableEditorPicker.Value.ShowTable(table, condition);
    }

    private async Task OnOpenPhaseAreaEditor(uint area)
    {
        USAGE.Count("3d_action", ("action", "open_phase_area"));
        var table = DatabaseTable.WorldTable("phase_area");
        var definition = definitionProvider.GetDefinitionByTableName(table);
        if (definition == null)
            Notify(NotificationType.Warning, "No phase_area editor definition for the current core");
        else
            await tableEditorPicker.Value.ShowTable(table, null, new DatabaseKey(area));
    }

    /// <summary>Opens the creature_template / gameobject_template editor for the entry in its own window, like the
    /// spawn row and loot editors (the definitions differ per core - resolved by table name). Already open in a tab:
    /// that tab is activated, so the template is never edited in two places at once.</summary>
    private async Task OnOpenTemplateEditor(OpenTemplateEditorRequest r)
    {
        var table = DatabaseTable.WorldTable(r.IsCreature ? "creature_template" : "gameobject_template");
        var definition = definitionProvider.GetDefinitionByTableName(table);
        if (definition == null)
        {
            statusBar.PublishNotification(new PlainNotification(NotificationType.Warning,
                $"No {table.Table} editor definition for the current core"));
            return;
        }
        var item = await tableOpenService.Value.Create(definition, new DatabaseKey(r.Entry));
        if (item == null)
            return;
        if (WDE.Common.Managers.DocumentManagerExtensions.TryFindDocument(documentManager.Value, item) is { } openTab)
        {
            documentManager.Value.ActiveDocument = openTab;
            return;
        }
        if (templateWindows.TryGetValue(new SpawnEntryKey(r.IsCreature, r.Entry), out var openWindow))
        {
            openWindow.Activate();
            return;
        }
        var document = editorRegistry.Value.GetEditor(item);
        var window = windowManager.Value.ShowStandaloneDocument(document, out var closed);
        templateWindows[new SpawnEntryKey(r.IsCreature, r.Entry)] = window;
        // the other direction: opening the same template from quick access/solution explorer activates this window
        var registration = documentManager.Value.RegisterStandaloneDocument(item, document, () => window.Activate());
        try
        {
            await closed;
        }
        finally
        {
            registration.Dispose();
            templateWindows.Remove(new SpawnEntryKey(r.IsCreature, r.Entry));
            (document as IDisposable)?.Dispose();
        }
    }

    private async Task OnOpenGossipMenuEditor(uint menuId)
    {
        await tableEditorPicker.Value.ShowTable(DatabaseTable.WorldTable("gossip_menu"), null, new DatabaseKey(menuId));
    }

    /// <summary>Opens the standalone loot editor for the entry - the loot service resolves the
    /// per-core loot-id indirection and editing mode itself.</summary>
    private Task OnOpenLootEditor(OpenLootEditorRequest r)
    {
        USAGE.Count("3d_action", ("action", "open_loot_editor"));
        lootService.Value.OpenStandaloneLootEditor(r.Type, r.Entry, 0);
        return Task.CompletedTask;
    }

    /// <summary>Opens the generic editor of an entry-keyed side table (vendor/trainer/spellclick/
    /// quest relations), filtered to the entry by the table's index key. The semantic kind maps to
    /// per-core candidate table names; the first one the active core defines wins.</summary>
    private async Task OnOpenSpawnRelatedTable(OpenSpawnRelatedTableRequest r)
    {
        USAGE.Count("3d_action", ("action", "open_related_table"));
        foreach (var name in CandidateTables(r))
        {
            var table = DatabaseTable.WorldTable(name);
            if (definitionProvider.GetDefinitionByTableName(table) == null)
                continue;
            await tableEditorPicker.Value.ShowTable(table, null, new DatabaseKey(r.Entry));
            return;
        }
        statusBar.PublishNotification(new PlainNotification(NotificationType.Warning,
            $"The current core has no editor definition for the {r.Table} table"));
    }

    private static string[] CandidateTables(OpenSpawnRelatedTableRequest r) => r.Table switch
    {
        SpawnRelatedTable.Vendor => new[] { "npc_vendor" },
        SpawnRelatedTable.Trainer => new[] { "npc_trainer" },
        SpawnRelatedTable.SpellClick => new[] { "npc_spellclick_spells" },
        SpawnRelatedTable.QuestStarter => r.IsCreature
            ? new[] { "creature_queststarter", "creature_questrelation" }
            : new[] { "gameobject_queststarter", "gameobject_questrelation" },
        SpawnRelatedTable.QuestEnder => r.IsCreature
            ? new[] { "creature_questender", "creature_involvedrelation" }
            : new[] { "gameobject_questender", "gameobject_involvedrelation" },
        _ => Array.Empty<string>(),
    };

    /// <summary>Sets arbitrary row fields (plain or foreign-table-flattened columns like
    /// "creature_addon.path_id") on the spawn's document row — same coalescing row reuse as moves,
    /// so it exports as one UPDATE (or folds into the INSERT of a session-created spawn).</summary>
    private async Task OnFieldsUpdate(SpawnFieldsUpdateRequest r)
    {
        USAGE.Count("3d_action", ("action", "spawn_fields_update"));
        var doc = await EnsureDoc(r.IsCreature);
        if (doc == null)
        {
            r.Result?.TrySetResult(new[] { "The spawn table editor is not available" });
            return;
        }

        var entity = FindRowByGuid(doc, r.Guid) ?? GetOrCreateSyntheticRow(r.IsCreature, r.Guid);
        bool needsInsert = !doc.Entities.Contains(entity);
        await LoadStoredValues(r.IsCreature, new[] { entity }, r.Fields.Select(f => ColumnFullName.Parse(f.Column)).ToArray());

        // resolve every column + value first: an unknown column or a value of a wrong type used to be dropped
        // silently (TrySetLong swallowed it) and the caller believed it was set; now nothing is applied then
        var problems = new List<string>();
        var changes = new List<CellChange>();
        foreach (var (column, value) in r.Fields)
        {
            var cell = entity.GetCell(ColumnFullName.Parse(column));
            if (cell == null)
            {
                problems.Add($"Unknown column '{column}'");
                continue;
            }
            if (!TryConvertCellValue(cell, value, out var converted, out var error))
            {
                problems.Add($"{column}: {error}");
                continue;
            }
            var change = new CellChange(cell, converted, GetCellValue(cell));
            if (!IsWithoutEffect(entity, ColumnFullName.Parse(column), change))
                changes.Add(change);
        }

        if (problems.Count > 0)
        {
            r.Result?.TrySetResult(problems);
            return;
        }

        if (changes.Count == 0) // e.g. the path of a creature which has one already: nothing to undo, nothing to save
        {
            r.Result?.TrySetResult(Array.Empty<string>());
            return;
        }

        ApplyOp(new EditOp
        {
            Description = r.Description,
            SetsFields = true,
            Redo = () =>
            {
                if (needsInsert && !doc.Entities.Contains(entity))
                    doc.ForceInsertEntity(entity, doc.Entities.Count);
                foreach (var (cell, value, _) in changes)
                    SetCellValue(cell, value);
            },
            Undo = () =>
            {
                foreach (var (cell, _, previous) in changes)
                    SetCellValue(cell, previous);
                DiscardPlaceholderUpdates(doc, entity);
            }
        });
        r.Result?.TrySetResult(Array.Empty<string>());
    }

    private async Task OnPhaseUpdate(SpawnPhaseUpdateRequest r)
    {
        USAGE.Count("3d_action", ("action", "spawn_phase_update"));
        var columns = PhaseColumns(r.Phase).Select(c => (column: ColumnFullName.Parse(c.column), c.value)).ToArray();
        var rows = new List<(SingleRowDbTableEditorViewModel doc, DatabaseEntity entity, bool needsInsert)>();
        var changes = new List<CellChange>();
        bool hasPhaseColumns = false;
        foreach (var kind in r.Spawns.GroupBy(s => s.IsCreature))
        {
            var doc = await EnsureDoc(kind.Key);
            if (doc == null)
                continue;
            var entities = kind.Select(s => FindRowByGuid(doc, s.Guid) ?? GetOrCreateSyntheticRow(kind.Key, s.Guid)).ToArray();
            await LoadStoredValues(kind.Key, entities, columns.Select(c => c.column).ToArray());
            foreach (var entity in entities)
            {
                rows.Add((doc, entity, !doc.Entities.Contains(entity)));
                foreach (var (column, value) in columns)
                {
                    if (entity.GetCell(column) is not { } cell)
                        continue;
                    hasPhaseColumns = true;
                    var change = new CellChange(cell, value, GetCellValue(cell));
                    if (!IsWithoutEffect(entity, column, change))
                        changes.Add(change);
                }
            }
        }

        if (!hasPhaseColumns)
        {
            Notify(NotificationType.Error, "Can't change the phase: the spawn table editor has no phase columns");
            return;
        }

        if (changes.Count == 0)
            return;

        ApplyOp(new EditOp
        {
            Description = r.Description,
            SetsFields = true,
            Redo = () =>
            {
                foreach (var (doc, entity, needsInsert) in rows)
                {
                    if (needsInsert && !doc.Entities.Contains(entity))
                        doc.ForceInsertEntity(entity, doc.Entities.Count);
                }
                foreach (var (cell, value, _) in changes)
                    SetCellValue(cell, value);
            },
            Undo = () =>
            {
                foreach (var (cell, _, previous) in changes)
                    SetCellValue(cell, previous);
                foreach (var (doc, entity, _) in rows)
                    DiscardPlaceholderUpdates(doc, entity);
            }
        });
    }

    private IEnumerable<(string column, object value)> PhaseColumns(SpawnPhase phase)
    {
        if (phaseProvider?.MaskColumn is { } mask)
            yield return (mask, (long)phase.Mask);
        if (phaseProvider?.PhaseIdColumn is { } id)
            yield return (id, (long)phase.PhaseId);
        if (phaseProvider?.PhaseGroupColumn is { } group)
            yield return (group, (long)phase.PhaseGroup);
    }

    private void SetPhaseOfNewRow(DatabaseEntity entity, SpawnPhase? phase)
    {
        if (phase == null)
            return;
        foreach (var (column, value) in PhaseColumns(phase.Value))
            TrySetLong(entity, column, (long)value);
    }

    private ImmutableDictionary<SpawnRef, PendingPhase> CollectPendingPhases()
    {
        if (phaseProvider == null)
            return ImmutableDictionary<SpawnRef, PendingPhase>.Empty;

        long? Value(DatabaseEntity entity, string? column) =>
            column != null && entity.GetCell(ColumnFullName.Parse(column)) is DatabaseField<long> cell && (cell.IsModified || !entity.ExistInDatabase)
                ? cell.Current.Value
                : null;

        var result = ImmutableDictionary.CreateBuilder<SpawnRef, PendingPhase>();
        foreach (var (isCreature, doc) in docs)
        {
            if (doc == null)
                continue;
            foreach (var entity in doc.Entities)
            {
                var phase = new PendingPhase((uint?)Value(entity, phaseProvider.MaskColumn), (int?)Value(entity, phaseProvider.PhaseIdColumn), (int?)Value(entity, phaseProvider.PhaseGroupColumn));
                if (!phase.IsEmpty)
                    result[new SpawnRef(isCreature, (uint)entity.Key[0])] = phase;
            }
        }
        return result.ToImmutable();
    }

    /// <summary>null = NULL</summary>
    private readonly record struct CellChange(IDatabaseField Cell, object? Value, object? Previous);

    /// <summary>The value is the current one. Not known (so not true) when the stored value could not be loaded.</summary>
    private bool IsWithoutEffect(DatabaseEntity row, ColumnFullName column, CellChange change)
        => Equals(change.Value, change.Previous) && (!syntheticRows.ContainsValue(row) || storedColumns.Contains((row, column)));

    // columns of synthetic rows which have the values from the database
    private readonly HashSet<(DatabaseEntity row, ColumnFullName column)> storedColumns = new();

    /// <summary>A synthetic row has default values, not the ones from the database: setting such a column to its default
    /// was no change for the document and nothing was saved, and undo brought the default back.</summary>
    private async Task LoadStoredValues(bool isCreature, IReadOnlyList<DatabaseEntity> rows, IReadOnlyList<ColumnFullName> columns)
    {
        var synthetic = syntheticRows.Values.ToHashSet();
        var toLoad = rows.Where(row => synthetic.Contains(row) && columns.Any(c => !storedColumns.Contains((row, c)))).ToDictionary(row => row.Key);
        if (toLoad.Count == 0)
            return;

        IReadOnlyList<DatabaseEntity> stored;
        try
        {
            stored = (await tableDataProvider.Value.Load(WorldTable(isCreature), null, null, null, toLoad.Keys.ToArray(), silent: true))?.Entities ?? new List<DatabaseEntity>();
        }
        catch (Exception e)
        {
            LOG.LogError(e, "Failed to load the stored values of the spawns");
            return;
        }

        var doc = docs[isCreature];
        foreach (var source in stored)
        {
            if (!toLoad.TryGetValue(source.Key, out var row))
                continue;
            foreach (var column in columns)
            {
                if (!storedColumns.Add((row, column)) || row.GetCell(column) is not { IsModified: false } cell || source.GetCell(column) is not { } value)
                    continue;
                switch (cell, value)
                {
                    case (DatabaseField<long> to, DatabaseField<long> from): SetStored(to, from); break;
                    case (DatabaseField<float> to, DatabaseField<float> from): SetStored(to, from); break;
                    case (DatabaseField<string> to, DatabaseField<string> from): SetStored(to, from); break;
                }
            }
            if (doc != null)
                DiscardPlaceholderUpdates(doc, row);
        }

        static void SetStored<T>(DatabaseField<T> to, DatabaseField<T> from) where T : IComparable<T>
        {
            if (from.Current.IsNull)
            {
                to.Original.SetNull();
                to.Current.SetNull();
            }
            else
            {
                to.Original.Value = from.Current.Value;
                to.Current.Value = from.Current.Value;
            }
        }
    }

    // long / float / string cells; null = NULL (only where the column can be null)
    private static bool TryConvertCellValue(IDatabaseField cell, object? value, out object? converted, out string? error)
    {
        converted = null;
        error = null;
        var culture = System.Globalization.CultureInfo.InvariantCulture;
        switch (cell)
        {
            case DatabaseField<long>:
                switch (value)
                {
                    case null: return true;
                    case long l: converted = l; return true;
                    case int i: converted = (long)i; return true;
                    case double d when d == Math.Floor(d): converted = (long)d; return true;
                    case string str when long.TryParse(str, System.Globalization.NumberStyles.Integer, culture, out var parsed): converted = parsed; return true;
                }
                error = $"expected an integer, got {value}";
                return false;
            case DatabaseField<float>:
                switch (value)
                {
                    case null: return true;
                    case long l: converted = (float)l; return true;
                    case int i: converted = (float)i; return true;
                    case float f: converted = f; return true;
                    case double d: converted = (float)d; return true;
                    case string str when float.TryParse(str, System.Globalization.NumberStyles.Float, culture, out var parsed): converted = parsed; return true;
                }
                error = $"expected a number, got {value}";
                return false;
            case DatabaseField<string>:
                converted = value switch
                {
                    null => null,
                    string str => str,
                    double d => d.ToString(culture),
                    float f => f.ToString(culture),
                    _ => Convert.ToString(value, culture)
                };
                return true;
        }
        error = "column type not supported";
        return false;
    }

    /// <summary>null = NULL</summary>
    private static object? GetCellValue(IDatabaseField cell) => cell switch
    {
        DatabaseField<long> l => l.Current.IsNull ? null : l.Current.Value,
        DatabaseField<float> f => f.Current.IsNull ? null : f.Current.Value,
        DatabaseField<string> s => s.Current.IsNull ? null : s.Current.Value,
        _ => null
    };

    private static void SetCellValue(IDatabaseField cell, object? value)
    {
        switch (cell)
        {
            case DatabaseField<long> l:
                if (value == null) l.Current.SetNull(); else l.Current.Value = (long)value;
                break;
            case DatabaseField<float> f:
                if (value == null) f.Current.SetNull(); else f.Current.Value = (float)value;
                break;
            case DatabaseField<string> s:
                if (value == null) s.Current.SetNull(); else s.Current.Value = (string)value;
                break;
        }
    }

    /// <summary>Answers the game's "what SQL would Save execute" request from the hosted documents
    /// (the same GenerateSaveQuery the documents' Save runs) - build only, nothing executes.</summary>
    private async Task OnGenerateQuery(WorldEditGenerateQueryRequest request)
    {
        try
        {
            var sb = new System.Text.StringBuilder();
            foreach (var (_, doc) in docs)
            {
                if (doc == null)
                    continue;
                var query = await doc.GenerateSaveQuery();
                if (!string.IsNullOrWhiteSpace(query.QueryString))
                    sb.AppendLine(query.QueryString.Trim());
            }
            request.Result.TrySetResult(sb.Length == 0 ? null : sb.ToString());
        }
        catch (Exception e)
        {
            request.Result.TrySetException(e);
        }
    }

    private Task OnCommand(WorldEditCommand command)
    {
        switch (command)
        {
            case WorldEditCommand.Save: return SaveAll();
            case WorldEditCommand.Undo: Undo(); break;
            case WorldEditCommand.Redo: Redo(); break;
        }
        return Task.CompletedTask;
    }

    // --- delete / move primitives ----------------------------------------------------------------

    // deleted=true: ensure the guid is queued for DELETE (removedKeys) via ForceRemoveEntity of a
    // non-phantom row; deleted=false: re-insert the row (which clears removedKeys) leaving it inert.
    private void SetDeleted(SingleRowDbTableEditorViewModel doc, DatabaseEntity entity, SpawnRef key, bool deleted)
    {
        if (deleted)
        {
            if (!doc.Entities.Contains(entity))
                doc.ForceInsertEntity(entity, doc.Entities.Count);
            doc.ForceRemoveEntity(entity); // -> removedKeys.Add(guid) -> DELETE on save
            pendingDeletes.Add(key);
        }
        else
        {
            if (!doc.Entities.Contains(entity))
                doc.ForceInsertEntity(entity, doc.Entities.Count); // -> removedKeys.Remove(guid)
            pendingDeletes.Remove(key);
        }
    }

    private static void ApplyTransform(DatabaseEntity entity, bool isCreature, float x, float y, float z, float o,
        Quaternion? rotation = null)
    {
        TrySetFloat(entity, "position_x", x);
        TrySetFloat(entity, "position_y", y);
        TrySetFloat(entity, "position_z", z);
        TrySetFloat(entity, "orientation", o);
        if (!isCreature)
        {
            if (rotation is { } q)
            {
                // the full quaternion is known (gizmo rotation / undo restore) - persist it verbatim,
                // including any tilt
                TrySetFloat(entity, "rotation0", q.X);
                TrySetFloat(entity, "rotation1", q.Y);
                TrySetFloat(entity, "rotation2", q.Z);
                TrySetFloat(entity, "rotation3", q.W);
            }
            else
            {
                // only yaw known (placement drag) - store it as a quaternion z/w pair
                TrySetFloat(entity, "rotation0", 0);
                TrySetFloat(entity, "rotation1", 0);
                TrySetFloat(entity, "rotation2", MathF.Sin(o / 2));
                TrySetFloat(entity, "rotation3", MathF.Cos(o / 2));
            }
        }
    }

    /// <summary>Keeps the published NewSpawns snapshot in sync when a spawn created this session is moved,
    /// so the game (re)creates its live instance at the current spot, not the original placement.</summary>
    private void UpdateNewSpawnTransform(bool isCreature, uint guid, Vector3 position, float orientation)
    {
        var i = newSpawns.FindIndex(s => s.IsCreature == isCreature && s.Guid == guid);
        if (i >= 0)
            newSpawns[i] = newSpawns[i] with { Position = position, Orientation = orientation };
    }

    // --- undo / redo / save ----------------------------------------------------------------------

    private void ApplyOp(EditOp op)
    {
        op.Redo();
        undoStack.Add(op);
        redoStack.Clear();
        PublishState();
    }

    private void Undo()
    {
        if (undoStack.Count == 0)
            return;
        var op = undoStack[^1];
        undoStack.RemoveAt(undoStack.Count - 1);
        op.Undo();
        redoStack.Add(op);
        PublishState();
    }

    private void Redo()
    {
        if (redoStack.Count == 0)
            return;
        var op = redoStack[^1];
        redoStack.RemoveAt(redoStack.Count - 1);
        op.Redo();
        undoStack.Add(op);
        PublishState();
    }

    private async Task SaveAll()
    {
        // re-entrancy guard: the game-side Save button can't await this (fire-and-forget event),
        // so rapid clicks would otherwise interleave two saves over the same documents
        if (saveInProgress)
            return;
        saveInProgress = true;
        try
        {
            await SaveAllCore();
        }
        finally
        {
            saveInProgress = false;
        }
    }

    private async Task SaveAllCore()
    {
        // save each document independently - one failing must not silently abort the other,
        // and the failure has to reach the user (in-view toast + status bar), not just the log
        List<string>? failures = null;
        foreach (var (isCreature, doc) in docs)
        {
            if (doc == null)
                continue;
            try
            {
                await doc.Save.ExecuteAsync(); // runs the live INSERT/DELETE/UPDATE SQL
                // register the change with the active session (no-op if none) - this is what makes spawns
                // first-class session citizens: a self-created-then-deleted spawn nets to nothing here.
                await sessionService.UpdateQuery(doc);
            }
            catch (Exception e)
            {
                LOG.LogError(e, "Failed to save {Kind} spawns", isCreature ? "creature" : "gameobject");
                (failures ??= new()).Add($"{(isCreature ? "creature" : "gameobject")} spawns: {e.Message}");
            }
        }

        if (failures != null)
        {
            // keep ALL pending state (even the successfully saved doc's - a retry Save is
            // idempotent DELETE+INSERT per row) so the user can fix the cause and just Save again
            Notify(NotificationType.Error, "Failed to save: " + string.Join("\n", failures));
            return;
        }

        // saved rows are materialized inside the document; our captured entity/op references become
        // stale, so the pending state resets. The game reads SaveCounter + LastSaveDeleted to remove
        // the committed-delete instances from the world; live instances of saved new spawns stay.
        lastSaveDeleted = pendingDeletes.ToArray();
        saveCounter++;
        undoStack.Clear();
        redoStack.Clear();
        pendingDeletes.Clear();
        pendingMoves.Clear();
        syntheticRows.Clear();
        storedColumns.Clear();
        newSpawns.Clear();
        PublishState();
        Notify(NotificationType.Success, "Spawn changes saved to database");
    }

    private void Notify(NotificationType type, string message)
    {
        statusBar.PublishNotification(new PlainNotification(type, message));
        // mirror into the 3D view as a toast - while world editing the status bar goes unnoticed
        eventAggregator.GetEvent<WorldSpawnEditNotificationEvent>()
            .Publish(new WorldSpawnEditNotification(type != NotificationType.Error, message));
    }

    // --- document hosting ------------------------------------------------------------------------

    private Task<SingleRowDbTableEditorViewModel?> EnsureDoc(bool isCreature)
    {
        if (docs.TryGetValue(isCreature, out var existing))
            return Task.FromResult(existing);
        if (docLoads.TryGetValue(isCreature, out var pending))
            return pending;

        var task = LoadDoc(isCreature);
        docLoads[isCreature] = task;
        return task;
    }

    private async Task<SingleRowDbTableEditorViewModel?> LoadDoc(bool isCreature)
    {
        var table = WorldTable(isCreature);
        var definition = definitionProvider.GetDefinitionByTableName(table);
        SingleRowDbTableEditorViewModel? doc = null;
        if (definition != null)
        {
            var solutionItem = new DatabaseTableSolutionItem(table, definition.IgnoreEquality);
            doc = containerProvider.Resolve<SingleRowDbTableEditorViewModel>((typeof(DatabaseTableSolutionItem), solutionItem));

            // keep the hidden document empty: match nothing, so its Entities only ever holds the rows
            // we add for pending edits (the ctor otherwise pages in the first rows of the table).
            doc.FilterViewModel.FilterText = "0 = 1";
            doc.FilterViewModel.SelectedColumn = doc.FilterViewModel.RawSqlColumn;
            await doc.FilterViewModel.ApplyFilter.ExecuteAsync();
        }

        docs[isCreature] = doc;
        docLoads.Remove(isCreature);
        return doc;
    }

    // --- state -----------------------------------------------------------------------------------

    private void PublishState()
    {
        revision++;
        eventAggregator.GetEvent<WorldSpawnEditStateChangedEvent>().Publish(new WorldSpawnEditState
        {
            Available = true,
            PendingDeletes = pendingDeletes.ToImmutableHashSet(),
            NewSpawns = newSpawns.ToArray(),
            PendingMoves = pendingMoves.ToImmutableDictionary(),
            PendingPhases = CollectPendingPhases(),
            // not the undo steps: a spawn which was deleted and restored leaves nothing to save
            HasChanges = pendingDeletes.Count > 0 || newSpawns.Count > 0 || pendingMoves.Count > 0 || undoStack.Any(op => op.SetsFields),
            CanUndo = undoStack.Count > 0,
            CanRedo = redoStack.Count > 0,
            NextUndo = undoStack.Count > 0 ? undoStack[^1].Description : null,
            NextRedo = redoStack.Count > 0 ? redoStack[^1].Description : null,
            Revision = revision,
            SaveCounter = saveCounter,
            LastSaveDeleted = lastSaveDeleted
        });
    }

    // --- helpers ---------------------------------------------------------------------------------

    private static DatabaseTable WorldTable(bool isCreature) =>
        DatabaseTable.WorldTable(isCreature ? "creature" : "gameobject");

    private DatabaseEntity GetOrCreateSyntheticRow(bool isCreature, uint guid)
    {
        var key = new SpawnRef(isCreature, guid);
        if (syntheticRows.TryGetValue(key, out var e))
            return e;
        var definition = definitionProvider.GetDefinitionByTableName(WorldTable(isCreature))!;
        var entity = modelGenerator.CreateEmptyEntity(definition, new DatabaseKey((long)guid), false);
        entity.ExistInDatabase = true; // an existing DB row we are about to delete / update
        // the key of the row is its real key, not an edit: without this every UPDATE also "set" the guid to itself
        // and an otherwise untouched row produced `UPDATE ... SET guid = N WHERE guid = N`
        foreach (var keyColumn in definition.GroupByKeys)
        {
            if (entity.GetCell(keyColumn) is DatabaseField<long> keyField)
                keyField.Original.Value = keyField.Current.Value;
        }
        syntheticRows[key] = entity;
        return entity;
    }

    /// <summary>The document row currently tracking this guid (session-created spawn or synthetic row
    /// for a touched existing spawn — all rows carry their real key from the start). Reusing this row
    /// for every subsequent edit is what makes edits COALESCE into a single INSERT (latest values) or
    /// a single UPDATE (all modified fields) per guid — creating a second row for the same guid makes
    /// the generated SQL contain duplicated statements.</summary>
    private static DatabaseEntity? FindRowByGuid(SingleRowDbTableEditorViewModel doc, uint guid)
    {
        var key = new DatabaseKey((long)guid);
        foreach (var e in doc.Entities)
        {
            if (e.Key == key)
                return e;
        }
        return null;
    }

    private static void TrySetLong(DatabaseEntity entity, string column, long value)
    {
        try { entity.SetTypedCellOrThrow(column, value); }
        catch { /* column not present in this core's definition - ignore */ }
    }

    private static void TrySetFloat(DatabaseEntity entity, string column, float value)
    {
        try { entity.SetTypedCellOrThrow(column, value); }
        catch { /* optional column */ }
    }

    private static long GetLong(DatabaseEntity entity, string column)
    {
        var cell = entity.GetCell(ColumnFullName.Parse(column));
        return cell is DatabaseField<long> f ? f.Current.Value : 0;
    }

    /// <summary>A synthetic row stands for an existing db spawn, but its original values are placeholders (the real
    /// row is never loaded). When an undo puts a cell back to such a placeholder, the document would "write the
    /// original value back" on save - an UPDATE to 0, i.e. the spawn moved to 0,0,0. Nothing of that row is
    /// pending anymore for those cells, so drop these updates.</summary>
    private void DiscardPlaceholderUpdates(SingleRowDbTableEditorViewModel doc, DatabaseEntity entity)
    {
        foreach (var synthetic in syntheticRows.Values)
        {
            if (ReferenceEquals(synthetic, entity))
            {
                doc.DiscardForcedCellUpdates(entity.Key);
                return;
            }
        }
    }

    private static readonly string[] TransformColumns =
        { "position_x", "position_y", "position_z", "orientation", "rotation0", "rotation1", "rotation2", "rotation3" };

    /// <summary>Snapshot of float cells (value + null state) to put them back exactly on undo.</summary>
    private static List<(DatabaseField<float> cell, bool isNull, float value)> CaptureCells(DatabaseEntity entity, string[] columns)
    {
        var result = new List<(DatabaseField<float>, bool, float)>(columns.Length);
        foreach (var column in columns)
        {
            if (entity.GetCell(ColumnFullName.Parse(column)) is DatabaseField<float> f)
                result.Add((f, f.Current.IsNull, f.Current.Value));
        }
        return result;
    }

    private static void RestoreCells(List<(DatabaseField<float> cell, bool isNull, float value)> cells)
    {
        foreach (var (cell, isNull, value) in cells)
        {
            if (isNull)
                cell.Current.SetNull();
            else
                cell.Current.Value = value;
        }
    }

    private static void RestoreCells(DatabaseEntity entity, List<(DatabaseField<float> cell, bool isNull, float value)> cells) => RestoreCells(cells);

    private static float GetFloat(DatabaseEntity entity, string column)
    {
        var cell = entity.GetCell(ColumnFullName.Parse(column));
        return cell is DatabaseField<float> f ? f.Current.Value : 0f;
    }
}
