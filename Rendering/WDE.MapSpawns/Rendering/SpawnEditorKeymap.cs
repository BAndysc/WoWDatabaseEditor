using System.Numerics;
using Hexa.NET.ImGui;
using TheEngine;
using TheEngine.Input;
using TheMaths;
using WDE.MapRenderer.Managers;
using WDE.MapSpawns.Models;
using WDE.MapSpawns.Models.AreaTriggers;
using WDE.MapSpawns.Models.CreatureLinking;
using WDE.MapSpawns.Models.Formations;
using WDE.MapSpawns.Models.Pools;
using WDE.MapSpawns.Models.SpawnGroups;
using WDE.MapSpawns.Models.Waypoints;
using WDE.MapSpawns.Models.WorldPoints;
using WDE.MapSpawns.ViewModels;
using IInputManager = TheEngine.Interfaces.IInputManager;
using Vector2 = System.Numerics.Vector2;
using Vector4 = System.Numerics.Vector4;

namespace WDE.MapSpawns.Rendering;

/// <summary>One row of the keymap: what to press, what it does, where it applies. Rows with an
/// <see cref="Execute"/> also appear in the command palette (F3) and run from there; rows without
/// one are documentation for interactions that live in their own handlers (drags, hold-modifiers).
/// </summary>
public sealed class KeyBinding
{
    public required string Keys { get; init; }
    public required string Name { get; init; }
    public string? Description { get; init; }
    public Func<bool>? Enabled { get; init; }
    public Action? Execute { get; init; }
}

/// <summary>
/// The spawn editor's declarative keymap - the single source of truth the shortcut cheat sheet
/// (F1) and the command palette (F3 / Ctrl+P) render from, and the dispatcher for the GLOBAL
/// hotkeys (tool digits, save/undo/redo, duplicate, frame-selected, add-spawn). Tool-local keys
/// (G/R/Del inside the modules, X/Y/Z during a grab) stay in their handlers but are documented
/// here, so the overlay can never drift from a key nobody remembered to list.
/// Owned by <see cref="SpawnViewer"/> (which drives <see cref="HandleHotkeys"/> every frame and
/// attaches the toolbar/picker/placement after construction - they are game-scope singletons by
/// convention of single resolution, not by container registration).
/// </summary>
public class SpawnEditorKeymap
{
    private readonly Engine engine;
    private readonly IInputManager inputManager;
    private readonly ISpawnEditorToolService toolService;
    private readonly IWorldSpawnEditService editService;
    private readonly IWaypointEditorService waypointService;
    private readonly ISpawnSelectionService selection;
    private readonly IWorldInteractionService interaction;
    private readonly IGameContext gameContext;
    private readonly IFormationEditorService formationService;
    private readonly ISpawnGroupEditorService spawnGroupService;
    private readonly IPoolEditorService poolService;
    private readonly ISafeLocEditorService safeLocService;
    private readonly ISpellTargetEditorService spellTargetService;
    private readonly ICreatureLinkEditorService linkService;
    private readonly IAreaTriggerEditorService areaTriggerService;
    private readonly SpawnEditorTutorial tutorial;
    private readonly Models.Phases.ISpawnPhaseService phases;
    private readonly IGamePhaseService gamePhases;

    private GameViewToolbar? toolbar;
    private SpawnPickerWindow? picker;
    private SpawnPlacementController? placement;

    private bool cheatSheetOpen;
    private bool paletteOpen;
    private bool paletteJustOpened;
    private string paletteFilter = "";
    private int paletteIndex;
    private readonly List<KeyBinding> paletteMatches = new();

    private readonly List<(string group, List<KeyBinding> bindings)> groups = new();

    public SpawnEditorKeymap(Engine engine,
        IInputManager inputManager,
        ISpawnEditorToolService toolService,
        IWorldSpawnEditService editService,
        IWaypointEditorService waypointService,
        ISpawnSelectionService selection,
        IWorldInteractionService interaction,
        IGameContext gameContext,
        IFormationEditorService formationService,
        ISpawnGroupEditorService spawnGroupService,
        IPoolEditorService poolService,
        ISafeLocEditorService safeLocService,
        ISpellTargetEditorService spellTargetService,
        ICreatureLinkEditorService linkService,
        IAreaTriggerEditorService areaTriggerService,
        SpawnEditorTutorial tutorial,
        Models.Phases.ISpawnPhaseService phases,
        IGamePhaseService gamePhases)
    {
        this.phases = phases;
        this.gamePhases = gamePhases;
        this.engine = engine;
        this.inputManager = inputManager;
        this.toolService = toolService;
        this.editService = editService;
        this.waypointService = waypointService;
        this.selection = selection;
        this.interaction = interaction;
        this.gameContext = gameContext;
        this.formationService = formationService;
        this.spawnGroupService = spawnGroupService;
        this.poolService = poolService;
        this.safeLocService = safeLocService;
        this.spellTargetService = spellTargetService;
        this.linkService = linkService;
        this.areaTriggerService = areaTriggerService;
        this.tutorial = tutorial;

        BuildBindings();
    }

    /// <summary>The palette needs the toolbar (save) and the picker/placement (add/duplicate);
    /// they are constructed alongside this class, so they arrive after the constructor.</summary>
    public void Attach(GameViewToolbar toolbar, SpawnPickerWindow picker, SpawnPlacementController placement)
    {
        this.toolbar = toolbar;
        this.picker = picker;
        this.placement = placement;
    }

    /// <summary>True while the cheat sheet, the palette or the quick tour is open - Escape then
    /// belongs to them, not to the step-out chain.</summary>
    public bool AnyOverlayOpen => cheatSheetOpen || paletteOpen || tutorial.IsOpen;

    public void OpenCheatSheet() => cheatSheetOpen = true;

    public void OpenPalette()
    {
        paletteOpen = true;
        paletteJustOpened = true;
        paletteFilter = "";
        paletteIndex = 0;
    }

    // ---- global hotkey dispatch --------------------------------------------------------------

    /// <summary>Game loop, every frame, before the tool modules run. ImGui text fields can't
    /// trigger anything here - the ImGui controller clears the engine key queue whenever ImGui
    /// wants the keyboard.</summary>
    public void HandleHotkeys()
    {
        var kb = inputManager.Keyboard;
        bool ctrl = kb.IsDown(Key.LeftCtrl) || kb.IsDown(Key.RightCtrl) || kb.IsDown(Key.LWin) || kb.IsDown(Key.RWin);
        bool shift = kb.IsDown(Key.LeftShift) || kb.IsDown(Key.RightShift);

        if (kb.JustPressed(Key.F1))
            cheatSheetOpen = !cheatSheetOpen;
        if (kb.JustPressed(Key.F3) || (ctrl && kb.JustPressed(Key.P)))
        {
            if (paletteOpen)
                paletteOpen = false;
            else
                OpenPalette();
        }
        if (AnyOverlayOpen && kb.JustPressed(Key.Escape))
        {
            cheatSheetOpen = false;
            paletteOpen = false;
            tutorial.Close();
        }

        // an in-flight grab (typed digits!) or placement owns the keyboard for everything below
        bool busy = interaction.IsCaptured || (placement?.IsPlacing ?? false);

        if (ctrl)
        {
            if (kb.JustPressed(Key.S))
                toolbar?.RequestSaveAll();
            else if (kb.JustPressed(Key.Z) && !busy)
            {
                if (shift)
                    RedoActive();
                else
                    UndoActive();
            }
            else if (kb.JustPressed(Key.Y) && !busy)
                RedoActive();
            else if (kb.JustPressed(Key.D) && !busy)
                DuplicateSelected();
            return;
        }

        if (busy)
            return;

        for (int digit = 0; digit <= 9; digit++)
        {
            if (kb.JustPressed((Key)((int)Key.D0 + digit)))
            {
                SelectTool(digit);
                break;
            }
        }

        if (kb.JustPressed(Key.F))
            FrameSelected();
        if (kb.JustPressed(Key.H))
            ShowOnlyPhaseOfSelected();
        if (kb.JustPressed(Key.B) && toolService.ActiveTool == SpawnEditorTool.Phase)
            phases.BrushArmed = !phases.BrushArmed;
        if (shift && kb.JustPressed(Key.A) && editService.IsAvailable)
            picker?.OpenFor(creatures: true);
    }

    /// <summary>Tool hotkeys 1-9 and 0 (toolbar order); unsupported tools are ignored, exactly like
    /// their disabled toolbar buttons.</summary>
    public void SelectTool(int digit)
    {
        var (tool, supported) = digit switch
        {
            1 => (SpawnEditorTool.Select, true),
            2 => (SpawnEditorTool.Waypoint, true),
            3 => (SpawnEditorTool.Formation, formationService.IsSupported),
            4 => (SpawnEditorTool.SpawnGroup, spawnGroupService.IsSupported),
            5 => (SpawnEditorTool.Pool, poolService.IsSupported),
            6 => (SpawnEditorTool.Graveyard, safeLocService.IsSupported),
            7 => (SpawnEditorTool.SpellTarget, spellTargetService.IsSupported),
            8 => (SpawnEditorTool.CreatureLink, linkService.IsSupported),
            9 => (SpawnEditorTool.AreaTrigger, areaTriggerService.IsSupported),
            0 => (SpawnEditorTool.Phase, phases.IsAvailable),
            _ => (SpawnEditorTool.Select, false),
        };
        if (supported)
            toolService.ActiveTool = tool;
    }

    /// <summary>H - and again: back to the default phase.</summary>
    private void ShowOnlyPhaseOfSelected()
    {
        if (!phases.IsAvailable || selection.SelectedSpawn.Value is not { } spawn)
            return;
        var ofSpawn = phases.PhasesOf(spawn.Phase);
        bool isOnlyShown = gamePhases.ActivePhases.Count == ofSpawn.Count && ofSpawn.All(phases.IsShown);
        phases.ShowOnly(!isOnlyShown ? ofSpawn : phases.IsMask ? phases.PhasesOf(phases.Default) : Array.Empty<uint>());
    }

    /// <summary>F - glide the camera to the selected spawn (framed from a few yards back).</summary>
    private void FrameSelected()
    {
        if (selection.SelectedSpawn.Value is { IsSpawned: true } spawn)
            gameContext.CameraManager.Relocate(spawn.WorldObject?.Position ?? spawn.Position, flyHere: true);
    }

    /// <summary>Which edit stack Ctrl+Z / the toolbar undo buttons target. Undo is TOOL-SCOPED:
    /// every 3D editor keeps its own stack, and the active tool decides which one the shared
    /// surfaces act on (the Select tool - and any tool without a stack of its own - falls through
    /// to the bridge's spawn-edit stack). The toolbar routes through this class
    /// (<see cref="GameViewToolbar"/>), so the two surfaces never disagree.</summary>
    public enum UndoScope
    {
        SpawnEdits,
        Waypoints,
        Formations,
        SpawnGroups,
        Pools,
        Graveyards,
        SpellTargets,
        CreatureLinks,
        AreaTriggers,
    }

    public UndoScope CurrentUndoScope => toolService.ActiveTool switch
    {
        // the waypoint stack lives on the OPEN path - without one there is nothing to scope to
        SpawnEditorTool.Waypoint when waypointService.SelectedPath != null => UndoScope.Waypoints,
        SpawnEditorTool.Formation => UndoScope.Formations,
        SpawnEditorTool.SpawnGroup => UndoScope.SpawnGroups,
        SpawnEditorTool.Pool => UndoScope.Pools,
        SpawnEditorTool.Graveyard => UndoScope.Graveyards,
        SpawnEditorTool.SpellTarget => UndoScope.SpellTargets,
        SpawnEditorTool.CreatureLink => UndoScope.CreatureLinks,
        SpawnEditorTool.AreaTrigger => UndoScope.AreaTriggers,
        _ => UndoScope.SpawnEdits,
    };

    /// <summary>Human-readable name of what the current scope undoes, for tooltips ("waypoint
    /// edit"...). Kept here so the toolbar's wording always matches the actual routing.</summary>
    public string UndoScopeLabel => CurrentUndoScope switch
    {
        UndoScope.Waypoints => "waypoint edit",
        UndoScope.Formations => "formation edit",
        UndoScope.SpawnGroups => "spawn group edit",
        UndoScope.Pools => "pool edit",
        UndoScope.Graveyards => "graveyard edit",
        UndoScope.SpellTargets => "spell target edit",
        UndoScope.CreatureLinks => "creature link edit",
        UndoScope.AreaTriggers => "area trigger edit",
        _ => "spawn edit",
    };

    public bool CanUndoActive => CurrentUndoScope switch
    {
        UndoScope.Waypoints => waypointService.CanUndo,
        UndoScope.Formations => formationService.CanUndo,
        UndoScope.SpawnGroups => spawnGroupService.CanUndo,
        UndoScope.Pools => poolService.CanUndo,
        UndoScope.Graveyards => safeLocService.CanUndo,
        UndoScope.SpellTargets => spellTargetService.CanUndo,
        UndoScope.CreatureLinks => linkService.CanUndo,
        UndoScope.AreaTriggers => areaTriggerService.CanUndo,
        _ => editService.IsAvailable && editService.CanUndo,
    };

    public bool CanRedoActive => CurrentUndoScope switch
    {
        UndoScope.Waypoints => waypointService.CanRedo,
        UndoScope.Formations => formationService.CanRedo,
        UndoScope.SpawnGroups => spawnGroupService.CanRedo,
        UndoScope.Pools => poolService.CanRedo,
        UndoScope.Graveyards => safeLocService.CanRedo,
        UndoScope.SpellTargets => spellTargetService.CanRedo,
        UndoScope.CreatureLinks => linkService.CanRedo,
        UndoScope.AreaTriggers => areaTriggerService.CanRedo,
        _ => editService.IsAvailable && editService.CanRedo,
    };

    public void UndoActive()
    {
        switch (CurrentUndoScope)
        {
            case UndoScope.Waypoints: waypointService.Undo(); break;
            case UndoScope.Formations: formationService.Undo(); break;
            case UndoScope.SpawnGroups: spawnGroupService.Undo(); break;
            case UndoScope.Pools: poolService.Undo(); break;
            case UndoScope.Graveyards: safeLocService.Undo(); break;
            case UndoScope.SpellTargets: spellTargetService.Undo(); break;
            case UndoScope.CreatureLinks: linkService.Undo(); break;
            case UndoScope.AreaTriggers: areaTriggerService.Undo(); break;
            default:
                if (editService.IsAvailable)
                    editService.Undo();
                break;
        }
    }

    public void RedoActive()
    {
        switch (CurrentUndoScope)
        {
            case UndoScope.Waypoints: waypointService.Redo(); break;
            case UndoScope.Formations: formationService.Redo(); break;
            case UndoScope.SpawnGroups: spawnGroupService.Redo(); break;
            case UndoScope.Pools: poolService.Redo(); break;
            case UndoScope.Graveyards: safeLocService.Redo(); break;
            case UndoScope.SpellTargets: spellTargetService.Redo(); break;
            case UndoScope.CreatureLinks: linkService.Redo(); break;
            case UndoScope.AreaTriggers: areaTriggerService.Redo(); break;
            default:
                if (editService.IsAvailable)
                    editService.Redo();
                break;
        }
    }

    private void DuplicateSelected()
    {
        if (editService.IsAvailable && toolService.ActiveTool == SpawnEditorTool.Select &&
            selection.SelectedSpawn.Value is { IsSpawned: true } spawn)
            placement?.BeginDuplicate(spawn is CreatureSpawnInstance, spawn.Entry, spawn.Guid);
    }

    // ---- the keymap data ----------------------------------------------------------------------

    private void BuildBindings()
    {
        bool HasSelection() => selection.SelectedSpawn.Value is { IsSpawned: true };
        bool EditAvailable() => editService.IsAvailable;

        groups.Add(("General", new List<KeyBinding>
        {
            new() { Keys = "1", Name = "Select tool", Execute = () => SelectTool(1) },
            new() { Keys = "2", Name = "Waypoints tool", Execute = () => SelectTool(2) },
            new() { Keys = "3", Name = "Creature formations tool", Enabled = () => formationService.IsSupported, Execute = () => SelectTool(3) },
            new() { Keys = "4", Name = "Spawn groups tool", Enabled = () => spawnGroupService.IsSupported, Execute = () => SelectTool(4) },
            new() { Keys = "5", Name = "Pools tool", Enabled = () => poolService.IsSupported, Execute = () => SelectTool(5) },
            new() { Keys = "6", Name = "Graveyards tool", Enabled = () => safeLocService.IsSupported, Execute = () => SelectTool(6) },
            new() { Keys = "7", Name = "Spell targets tool", Enabled = () => spellTargetService.IsSupported, Execute = () => SelectTool(7) },
            new() { Keys = "8", Name = "Creature linking tool", Enabled = () => linkService.IsSupported, Execute = () => SelectTool(8) },
            new() { Keys = "9", Name = "Area triggers tool", Enabled = () => areaTriggerService.IsSupported, Execute = () => SelectTool(9) },
            new() { Keys = "0", Name = "Phases tool", Enabled = () => phases.IsAvailable, Execute = () => SelectTool(0) },
            new() { Keys = "H", Name = "Show only the phase of the selected spawn", Description = "Again: back to the default phase", Enabled = () => phases.IsAvailable && HasSelection(), Execute = ShowOnlyPhaseOfSelected },
            new() { Keys = "Esc", Name = "Step out: back to the Select tool, then deselect", Description = "Innermost thing first: an open popup, a grab, a placement, pen mode, the point selection" },
            new() { Keys = "Ctrl+S", Name = "Save all 3D editors", Execute = () => toolbar?.RequestSaveAll() },
            new() { Keys = "Ctrl+Z", Name = "Undo", Description = "Tool-scoped: undoes the ACTIVE tool's edits (waypoints, formations, groups, pools...); the Select tool undoes spawn edits",
                Enabled = () => CanUndoActive, Execute = UndoActive },
            new() { Keys = "Ctrl+Shift+Z / Ctrl+Y", Name = "Redo", Description = "Tool-scoped: redoes the ACTIVE tool's edits; the Select tool redoes spawn edits",
                Enabled = () => CanRedoActive, Execute = RedoActive },
            new() { Keys = "Shift+A", Name = "Add a spawn (opens the picker)", Enabled = EditAvailable, Execute = () => picker?.OpenFor(creatures: true) },
            new() { Keys = "F1", Name = "Keyboard shortcuts overlay", Execute = () => cheatSheetOpen = true },
            new() { Keys = "F3 / Ctrl+P", Name = "Command palette", Execute = OpenPalette },
            new() { Keys = "", Name = "Quick tour", Execute = () => tutorial.Open() },
        }));

        groups.Add(("Camera", new List<KeyBinding>
        {
            new() { Keys = "W / A / S / D", Name = "Fly forward / left / back / right" },
            new() { Keys = "E / Q", Name = "Fly up / down" },
            new() { Keys = "hold Shift", Name = "Fly fast" },
            new() { Keys = "hold N", Name = "Fly slow" },
            new() { Keys = "RMB drag", Name = "Look around" },
            new() { Keys = "Wheel", Name = "Zoom (dolly along the view)" },
            new() { Keys = "Wheel while RMB", Name = "Change the fly speed", Description = "The multiplier sticks; shown next to the coordinates" },
            new() { Keys = "MMB drag", Name = "Orbit", Description = "Around the selected spawn when it is in view, else around what the camera looks at" },
            new() { Keys = "Shift+MMB drag", Name = "Pan" },
            new() { Keys = "F", Name = "Fly to the selected spawn", Enabled = HasSelection, Execute = FrameSelected },
        }));

        groups.Add(("Select tool", new List<KeyBinding>
        {
            new() { Keys = "Click", Name = "Select a spawn (empty ground: deselect)" },
            new() { Keys = "Double-click", Name = "Edit the spawn's table row" },
            new() { Keys = "Right-click", Name = "Context menu / add a creature or gameobject" },
            new() { Keys = "G", Name = "Grab the selected spawn", Description = "G again mid-grab: snap to the nearest surface" },
            new() { Keys = "R", Name = "Rotate the selected spawn (faces the cursor)" },
            new() { Keys = "Del", Name = "Mark for deletion (Del again restores)", Enabled = () => EditAvailable() && HasSelection() },
            new() { Keys = "Ctrl+D", Name = "Duplicate the selected spawn", Enabled = () => EditAvailable() && HasSelection(), Execute = DuplicateSelected },
        }));

        groups.Add(("While grabbing / rotating", new List<KeyBinding>
        {
            new() { Keys = "X / Y / Z", Name = "Lock the move to a world axis (same key: unlock)" },
            new() { Keys = "type digits", Name = "Exact distance (yards) or rotation (degrees)", Description = "Backspace edits, Enter or click applies" },
            new() { Keys = "hold Ctrl", Name = "Snap: 0.5 yd grid / 15° steps" },
            new() { Keys = "hold Shift", Name = "Precision (slow) motion" },
            new() { Keys = "hold Alt", Name = "Raise / lower instead of sliding" },
            new() { Keys = "Click / Enter", Name = "Drop (commit)" },
            new() { Keys = "Esc", Name = "Cancel and restore the old transform" },
        }));

        groups.Add(("Placing a new spawn", new List<KeyBinding>
        {
            new() { Keys = "Click, drag, release", Name = "Pin the spawn, aim its facing, commit" },
            new() { Keys = "hold Shift", Name = "Keep placing more after the drop" },
            new() { Keys = "Esc / right-click", Name = "Cancel the placement" },
        }));

        groups.Add(("Waypoints tool", new List<KeyBinding>
        {
            new() { Keys = "P", Name = "Pen mode: click terrain to append points (Esc leaves)" },
            new() { Keys = "Click a line", Name = "Insert a point on that segment (and drag it)" },
            new() { Keys = "G", Name = "Grab the selected point" },
            new() { Keys = "Del", Name = "Delete the selected point" },
            new() { Keys = "Double-click a point", Name = "All the point's properties (popover)" },
            new() { Keys = "Esc", Name = "Leave pen mode, then deselect the point, then back to Select" },
        }));

        groups.Add(("Creature formations & links", new List<KeyBinding>
        {
            new() { Keys = "Drag creature -> creature", Name = "Create the link (member -> leader / slave -> master)" },
            new() { Keys = "Click an arrow", Name = "Select the link" },
            new() { Keys = "Del", Name = "Remove the selected link" },
        }));

        groups.Add(("Spawn groups & pools", new List<KeyBinding>
        {
            new() { Keys = "Click a member", Name = "Select its group / pool" },
            new() { Keys = "Click an ungrouped spawn", Name = "Toggle it into the pending selection (green)" },
        }));

        groups.Add(("Phases tool", new List<KeyBinding>
        {
            new() { Keys = "Click", Name = "Pick or unpick a spawn" },
            new() { Keys = "Alt+Click", Name = "Edit the phase of a spawn" },
            new() { Keys = "B", Name = "Brush: drag to pick all spawns under it", Description = "Alt+drag takes them out, Esc stops" },
        }));

        groups.Add(("Panels", new List<KeyBinding>
        {
            new() { Keys = "Double-click a tree row", Name = "Fly the camera there (loads the map if needed)" },
            new() { Keys = "Enter in the tree", Name = "Fly to the highlighted row" },
            new() { Keys = "", Name = "Gizmo: Move", Enabled = () => toolService.ActiveTool.Supports(GizmoMode.Translate), Execute = () => toolService.GizmoMode = GizmoMode.Translate },
            new() { Keys = "", Name = "Gizmo: Rotate", Enabled = () => toolService.ActiveTool.Supports(GizmoMode.Rotate), Execute = () => toolService.GizmoMode = GizmoMode.Rotate },
            new() { Keys = "", Name = "Toggle the on-screen gizmo handles", Description = "G/R grabs keep working - for keyboard-first editing", Execute = () => toolService.ShowGizmoHandles = !toolService.ShowGizmoHandles },
        }));
    }

    // ---- rendering ------------------------------------------------------------------------------

    public void RenderGUI()
    {
        DrawCheatSheet();
        DrawPalette();
    }

    private void DrawCheatSheet()
    {
        if (!cheatSheetOpen)
            return;

        var viewport = ImGui.GetMainViewport();
        ImGui.SetNextWindowPos(viewport.Pos + viewport.Size * 0.5f, ImGuiCond.Appearing, new Vector2(0.5f, 0.5f));
        ImGui.SetNextWindowSize(new Vector2(720, MathF.Min(640, viewport.Size.Y * 0.85f)), ImGuiCond.Appearing);
        if (!ImGui.Begin("Keyboard shortcuts"u8, ref cheatSheetOpen, ImGuiWindowFlags.NoSavedSettings | ImGuiWindowFlags.NoCollapse))
        {
            ImGui.End();
            return;
        }

        ImGui.TextDisabled("F1 toggles this overlay · every key the 3D spawn editor understands"u8);
        ImGui.Separator();

        foreach (var (group, bindings) in groups)
        {
            ImGui.SeparatorText(group);
            if (ImGui.BeginTable($"##keys_{group}", 2, ImGuiTableFlags.SizingStretchProp))
            {
                ImGui.TableSetupColumn("keys"u8, ImGuiTableColumnFlags.WidthFixed, 190f);
                ImGui.TableSetupColumn("action"u8);
                foreach (var b in bindings)
                {
                    if (b.Keys.Length == 0)
                        continue; // palette-only commands aren't keyboard rows
                    ImGui.TableNextRow();
                    ImGui.TableNextColumn();
                    ImGui.TextColored(new Vector4(1f, 0.85f, 0.45f, 1f), b.Keys);
                    ImGui.TableNextColumn();
                    ImGui.TextUnformatted(b.Name);
                    if (b.Description != null)
                        ImGui.TextDisabled(b.Description);
                }
                ImGui.EndTable();
            }
        }

        ImGui.Separator();
        if (ImGui.Button("Close"u8, new Vector2(120, 0)))
            cheatSheetOpen = false;
        ImGui.SameLine();
        ImGui.TextDisabled("Esc closes too"u8);
        ImGui.End();
    }

    private void DrawPalette()
    {
        if (!paletteOpen)
            return;

        var viewport = ImGui.GetMainViewport();
        ImGui.SetNextWindowPos(new Vector2(viewport.Pos.X + viewport.Size.X * 0.5f, viewport.Pos.Y + viewport.Size.Y * 0.22f),
            ImGuiCond.Always, new Vector2(0.5f, 0f));
        ImGui.SetNextWindowSize(new Vector2(460, 0), ImGuiCond.Always);
        if (!ImGui.Begin("##command_palette"u8, ref paletteOpen,
                ImGuiWindowFlags.NoSavedSettings | ImGuiWindowFlags.NoCollapse | ImGuiWindowFlags.NoTitleBar | ImGuiWindowFlags.NoResize))
        {
            ImGui.End();
            return;
        }

        if (paletteJustOpened)
            ImGui.SetKeyboardFocusHere();
        ImGui.SetNextItemWidth(-1);
        bool submitted = ImGui.InputTextWithHint("##palette_filter"u8, "Type a command..."u8, ref paletteFilter, 128,
            ImGuiInputTextFlags.EnterReturnsTrue);
        paletteJustOpened = false;

        // filtered, executable commands only (display-only rows can't run from here)
        paletteMatches.Clear();
        foreach (var (_, bindings) in groups)
        {
            foreach (var b in bindings)
            {
                if (b.Execute == null)
                    continue;
                if (paletteFilter.Length > 0 &&
                    b.Name.IndexOf(paletteFilter, StringComparison.OrdinalIgnoreCase) < 0)
                    continue;
                paletteMatches.Add(b);
            }
        }

        if (paletteMatches.Count == 0)
        {
            ImGui.TextDisabled("No matching command"u8);
        }
        else
        {
            paletteIndex = Math.Clamp(paletteIndex, 0, paletteMatches.Count - 1);
            if (ImGui.IsKeyPressed(ImGuiKey.DownArrow))
                paletteIndex = (paletteIndex + 1) % paletteMatches.Count;
            if (ImGui.IsKeyPressed(ImGuiKey.UpArrow))
                paletteIndex = (paletteIndex - 1 + paletteMatches.Count) % paletteMatches.Count;

            float rowHeight = ImGui.GetTextLineHeightWithSpacing();
            if (ImGui.BeginChild("##palette_list"u8, new Vector2(0, MathF.Min(paletteMatches.Count, 10.5f) * rowHeight + 8)))
            {
                for (int i = 0; i < paletteMatches.Count; ++i)
                {
                    var b = paletteMatches[i];
                    bool enabled = b.Enabled?.Invoke() ?? true;
                    if (!enabled)
                        ImGui.BeginDisabled();
                    if (ImGui.Selectable($"{b.Name}##pal{i}", i == paletteIndex))
                    {
                        paletteIndex = i;
                        RunPaletteCommand(b);
                    }
                    if (!enabled)
                        ImGui.EndDisabled();
                    if (b.Keys.Length > 0)
                    {
                        ImGui.SameLine(MathF.Max(0, ImGui.GetWindowWidth() - ImGui.CalcTextSize(b.Keys).X - 16));
                        ImGui.TextDisabled(b.Keys);
                    }
                }
            }
            ImGui.EndChild();

            if (submitted)
                RunPaletteCommand(paletteMatches[paletteIndex]);
        }

        if (ImGui.IsKeyPressed(ImGuiKey.Escape))
            paletteOpen = false;

        ImGui.End();
    }

    private void RunPaletteCommand(KeyBinding binding)
    {
        if (binding.Enabled?.Invoke() ?? true)
        {
            paletteOpen = false;
            binding.Execute?.Invoke();
        }
    }
}
