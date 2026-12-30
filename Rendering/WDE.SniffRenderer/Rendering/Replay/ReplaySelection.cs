using System.Windows.Input;
using Prism.Commands;
using TheEngine.Components;
using TheEngine.ECS;
using TheEngine.Input;
using TheEngine.Interfaces;
using TheEngine.Structures;
using TheMaths;
using WDE.Common.Database;
using WDE.Common.Utils;
using WDE.MapRenderer.Managers;
using WDE.MapRenderer.Utils;
using WDE.MapSpawns.Models;
using WDE.PacketViewer.Services;
using WowPacketParser.Proto;

namespace WDE.SniffRenderer.Rendering;

/// <summary>Which object is under the mouse, which one is selected and what can be done with it.</summary>
public sealed class ReplaySelection : IDisposable
{
    private sealed record MenuTarget(int Index, UniversalGuid Guid, long Time, int MapId, Vector4 Place, Vector3 FirstSeenPosition, float FirstSeenOrientation);

    private readonly ReplayScene scene;
    private readonly FakeSniffDocumentViewModel sniffDocument;
    private readonly ReplayNames names;
    private readonly IGameContext gameContext;
    private readonly IEntityManager entityManager;
    private readonly IRenderManager renderManager;
    private readonly IInputManager inputManager;
    private readonly IWorldInteractionService interaction;
    private readonly ICachedDatabaseProvider databaseProvider;
    private readonly HighlightPostProcess hoverHighlight;
    private readonly HighlightPostProcess selectionHighlight;
    private readonly List<Entity?> highlighted = new();

    // the object right-clicked last, with its places snapshotted at click time (on the engine
    // thread) - GenerateContextMenu/commands run on the UI thread and must not chase live replay state
    private volatile MenuTarget? menuTarget;
    private readonly ICommand importAtCurrentPositionCommand;
    private readonly ICommand importAtFirstSeenPositionCommand;
    private readonly ICommand showSniffedPathsCommand;
    private readonly ICommand changeFilterCommand;
    private readonly ICommand findRelatedCommand;
    // set on the UI thread (menu command), consumed by Update on the engine thread
    private volatile MenuTarget? pathsRequested;

    /// <summary>-1 = none</summary>
    public int Hovered { get; private set; } = -1;
    public int Selected { get; private set; } = -1;

    public ReplaySelection(ReplayScene scene, IGameContext gameContext, IInputManager inputManager, IWorldInteractionService interaction,
        IWorldSpawnEditService spawnEditService, ICachedDatabaseProvider databaseProvider,
        FakeSniffDocumentViewModel sniffDocument, ReplayNames names)
    {
        this.sniffDocument = sniffDocument;
        this.names = names;
        this.scene = scene;
        this.gameContext = gameContext;
        this.inputManager = inputManager;
        this.interaction = interaction;
        this.databaseProvider = databaseProvider;
        entityManager = gameContext.EntityManager;
        renderManager = gameContext.Engine.RenderManager;
        hoverHighlight = new HighlightPostProcess(gameContext.Engine, Color.Aqua);
        selectionHighlight = new HighlightPostProcess(gameContext.Engine, Color.Aqua);
        renderManager.AddPostprocess(hoverHighlight);
        renderManager.AddPostprocess(selectionHighlight);

        // executed on the UI thread; CreateSpawn only publishes an event the bridge answers there
        importAtCurrentPositionCommand = new DelegateCommand(() =>
        {
            if (menuTarget is { } target && spawnEditService.IsAvailable)
                spawnEditService.CreateSpawn(true, target.Guid.Entry, target.MapId, target.Place.XYZ(), target.Place.W);
        }, () => spawnEditService.IsAvailable);
        importAtFirstSeenPositionCommand = new DelegateCommand(() =>
        {
            if (menuTarget is { } target && spawnEditService.IsAvailable)
                spawnEditService.CreateSpawn(true, target.Guid.Entry, target.MapId, target.FirstSeenPosition, target.FirstSeenOrientation);
        }, () => spawnEditService.IsAvailable);
        showSniffedPathsCommand = new DelegateCommand(() => pathsRequested = menuTarget);
        changeFilterCommand = new DelegateCommand<object>(change =>
        {
            if (menuTarget is { } target && change is FilterChange filterChange)
                sniffDocument.ChangeFilter(filterChange, target.Guid);
        });
        findRelatedCommand = new DelegateCommand(() =>
        {
            if (menuTarget is { } target)
                sniffDocument.FindRelated(target.Guid, target.Time);
        });
    }

    /// <summary>-1 = nothing</summary>
    public void Select(int index) => Selected = index;

    public void Update(SniffPathsWindow pathsWindow)
    {
        Hovered = PickObject();
        if (inputManager.Mouse.HasJustClicked(MouseButton.Left))
            Selected = Hovered;

        // right click over a sniffed object feeds the NATIVE context menu (IGameModule.GenerateContextMenu,
        // shown by the Avalonia layer merged with the spawn editor's items)
        if (inputManager.Mouse.HasJustClicked(MouseButton.Right))
        {
            menuTarget = Hovered < 0 ? null : CreateMenuTarget(Hovered);
            if (menuTarget != null)
                interaction.UsePointerThisFrame();
        }

        if (pathsRequested is { } requested)
        {
            pathsRequested = null;
            pathsWindow.Open(requested.Guid);
        }
    }

    private int PickObject()
    {
        // deferred pick: stall-free (the sync PickObject drains the GPU queue - at one pick per
        // frame it alone halved the framerate); the result is a couple frames stale, so the entity may be gone by now.
        // GetRoot (unlike a raw CopyParentTransform walk) is destroyed-entity-safe.
        var picked = renderManager.PickObjectDeferred(inputManager.Mouse.NormalizedPosition);
        if (!picked.IsEmpty())
            picked = picked.GetRoot(entityManager);
        return !picked.IsEmpty() && entityManager.Exist(picked) && entityManager.HasComponent<ReplayModel>(picked)
            ? entityManager.GetComponent<ReplayModel>(picked).Index
            : -1;
    }

    private MenuTarget CreateMenuTarget(int index)
    {
        var obj = scene.GetObject(index);
        var firstSeen = obj.Exists.FirstTimestamp ?? 0; // usually the true spawn point of a pathing npc
        return new MenuTarget(index, scene.GetGuid(index), scene.Clock.Time, scene.MapId,
            scene.GetPlaceAt(obj, scene.Clock.Time), // what the user sees (vehicle offsets included)
            obj.Position.GetValueAt(firstSeen), obj.Orientation.GetValueAt(firstSeen));
    }

    public void Render()
    {
        Highlight(hoverHighlight, Hovered);
        Highlight(selectionHighlight, Selected);
    }

    private void Highlight(HighlightPostProcess highlight, int index)
    {
        highlighted.Clear();
        if (scene.GetShownUnit(index) is { } unit)
            highlighted.Add(unit.WorldObjectEntity);
        highlight.Render(highlighted);
    }

    /// <summary>Items for the native (Avalonia) game-view context menu - merged with the spawn
    /// editor's items by <see cref="WDE.MapRenderer.GameManager"/>. Import = a pending creature
    /// spawn via the spawn editor (dithered ghost, undo, one Save, session-tracked).</summary>
    public IEnumerable<(string, ICommand, object?)>? GenerateContextMenu()
    {
        if (menuTarget is not { } target)
            return null;

        var guid = target.Guid;
        var items = new List<(string, ICommand, object?)>();
        if (guid.Type is UniversalHighGuid.Creature or UniversalHighGuid.Vehicle)
        {
            var name = databaseProvider.GetCachedCreatureTemplate(guid.Entry)?.Name ?? "creature";
            items.Add(($"Import spawn {name} (current position)", importAtCurrentPositionCommand, null));
            items.Add(($"Import spawn {name} (first seen position)", importAtFirstSeenPositionCommand, null));
            if (scene.Replay.Movements.TryGetValue(guid, out var movement) && SniffPathsWindow.HasUsablePath(movement))
                items.Add(($"Sniffed paths of {name}...", showSniffedPathsCommand, null));
        }
        if (sniffDocument.HasPacketDocument)
            AddFilterItems(items, guid);
        return items.Count == 0 ? null : items;
    }

    private void AddFilterItems(List<(string, ICommand, object?)> items, UniversalGuid guid)
    {
        var name = names.Of(guid);
        if (items.Count > 0)
            items.Add(Separator);
        // the filter of the sniff: "add" is the same as "only" when nobody was chosen yet
        if (sniffDocument.FilterShowsOnlySome)
        {
            items.Add(($"Add this {name} to the filter", changeFilterCommand, FilterChange.AddThis));
            if (guid.Entry != 0)
                items.Add(($"Add every {name} ({guid.Entry}) to the filter", changeFilterCommand, FilterChange.AddEntry));
        }
        items.Add(($"Filter: only this {name}", changeFilterCommand, FilterChange.OnlyThis));
        if (guid.Entry != 0)
            items.Add(($"Filter: only every {name} ({guid.Entry})", changeFilterCommand, FilterChange.OnlyEntry));
        items.Add(($"Filter: without this {name}", changeFilterCommand, FilterChange.HideThis));
        if (guid.Entry != 0)
            items.Add(($"Filter: without any {name} ({guid.Entry})", changeFilterCommand, FilterChange.HideEntry));
        items.Add(Separator);
        items.Add(("Find related packets from here", findRelatedCommand, null));
    }

    // how the view knows a line between items
    private static readonly (string, ICommand, object?) Separator = ("-", AlwaysDisabledCommand.Command, null);

    public void Dispose()
    {
        renderManager.RemovePostprocess(hoverHighlight);
        renderManager.RemovePostprocess(selectionHighlight);
        hoverHighlight.Dispose();
        selectionHighlight.Dispose();
    }
}
