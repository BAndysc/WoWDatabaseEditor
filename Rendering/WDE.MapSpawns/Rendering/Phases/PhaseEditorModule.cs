using System.Windows.Input;
using Prism.Commands;
using Prism.Events;
using TheEngine;
using TheEngine.Components;
using TheEngine.ECS;
using TheEngine.Entities;
using TheEngine.Interfaces;
using TheEngine.PhysicsSystem;
using TheMaths;
using WDE.Common.Utils;
using WDE.MapRenderer;
using WDE.MapRenderer.Managers;
using WDE.MapRenderer.Managers.Entities;
using WDE.MapSpawns.Models;
using WDE.MapSpawns.Models.Phases;
using WDE.MapSpawns.Models.Waypoints;
using WDE.MapSpawns.ViewModels;
using MouseButton = TheEngine.Input.MouseButton;

namespace WDE.MapSpawns.Rendering.Phases;

/// <summary>The Phases tool: pick spawns one by one or with a brush, then move or copy them all to a phase. Shows where
/// the phases nearby are.</summary>
public class PhaseEditorModule : IGameModule
{
    private const float DecalVerticalHalf = 5;
    private const float DecalRadius = 1.6f;
    private const int MaxDecals = 256;
    private const float BrushMaxHeightDifference = 40;

    private static readonly Vector4 PickedColor = new(0.30f, 0.95f, 0.45f, 0.95f);
    private static readonly Vector4 BrushColor = new(1f, 1f, 1f, 0.5f);

    private readonly IGameContext gameContext;
    private readonly ISpawnEditorToolService toolService;
    private readonly ISpawnPhaseService phases;
    private readonly IGamePhaseService gamePhases;
    private readonly ISpawnsContainer spawnsContainer;
    private readonly IWorldSpawnEditService editService;
    private readonly IRenderManager renderManager;
    private readonly IEntityManager entityManager;
    private readonly IInputManager inputManager;
    private readonly IWorldInteractionService interaction;
    private readonly IGameViewOverlayService overlays;
    private readonly RaycastSystem raycastSystem;
    private readonly ISpawnSelectionService selection;
    private readonly IGameNotificationService notifications;
    private readonly PlayerPhaseView playerView;
    private readonly PhaseInspector inspector;

    private readonly List<SpawnInstance> picked = new();
    private readonly HashSet<SpawnInstance> pickedSet = new();
    private readonly List<SpawnInstance> spawnsScratch = new();
    private readonly List<Entity> decals = new();
    private int enabledDecals;
    private ITexture? decalTexture;
    private bool painting;
    private readonly Queue<Action> menuActions = new();
    private List<(string, ICommand, object?)>? contextMenuItems;

    public PhaseOutlines Outlines { get; }
    public IReadOnlyList<SpawnInstance> Picked => picked;
    public float BrushRadius = 15;
    public bool PickCreatures = true;
    public bool PickGameObjects = true;

    public object? ViewModel => null;

    public PhaseEditorModule(IGameContext gameContext,
        ISpawnEditorToolService toolService,
        ISpawnPhaseService phases,
        IGamePhaseService gamePhases,
        ISpawnsContainer spawnsContainer,
        IWorldSpawnEditService editService,
        IRenderManager renderManager,
        IEntityManager entityManager,
        IInputManager inputManager,
        IWorldInteractionService interaction,
        IGameViewOverlayService overlays,
        RaycastSystem raycastSystem,
        ISpawnSelectionService selection,
        IGameNotificationService notifications,
        IWaypointEditorService paths,
        IUIManager uiManager,
        SpawnPhaseSection phaseSection,
        PlayerPhaseView playerView,
        PlayerPhaseSection playerSection)
    {
        this.gameContext = gameContext;
        this.toolService = toolService;
        this.phases = phases;
        this.gamePhases = gamePhases;
        this.spawnsContainer = spawnsContainer;
        this.editService = editService;
        this.renderManager = renderManager;
        this.entityManager = entityManager;
        this.inputManager = inputManager;
        this.interaction = interaction;
        this.overlays = overlays;
        this.raycastSystem = raycastSystem;
        this.selection = selection;
        this.notifications = notifications;
        this.playerView = playerView;
        Outlines = new PhaseOutlines(phases, spawnsContainer, gameContext, paths, editService, uiManager);
        inspector = new PhaseInspector(this, phases, gamePhases, editService, gameContext, phaseSection,
            playerSection);
    }

    public void Initialize()
    {
        decalTexture = SpawnDecalTexture.BuildCircleTexture(gameContext);
        overlays.SetSection(SpawnEditorTool.Phase, inspector);
    }

    public void Dispose()
    {
        overlays.SetSection(SpawnEditorTool.Phase, null);
        Outlines.Clear();
        foreach (var decal in decals)
        {
            if (entityManager.Exist(decal))
                entityManager.DestroyEntity(decal);
        }
        decals.Clear();
        if (decalTexture != null)
            gameContext.Engine.TextureManager.DisposeTexture(decalTexture);
        decalTexture = null;
    }

    public void Update(float delta)
    {
        lock (menuActions)
        {
            while (menuActions.TryDequeue(out var action))
                action();
        }

        playerView.Update();
        if (toolService.ActiveTool != SpawnEditorTool.Phase)
        {
            if (picked.Count > 0)
                ClearPicked();
            phases.BrushArmed = false;
            painting = false;
            Outlines.Clear();
            DisableDecalsFrom(0);
            return;
        }

        for (int i = picked.Count - 1; i >= 0; i--)
        {
            if (picked[i].RemovedFromWorld)
            {
                pickedSet.Remove(picked[i]);
                picked.RemoveAt(i);
            }
        }

        Outlines.Update(delta);
        Vector3? brush = null;
        if (!interaction.IsCaptured)
        {
            if (phases.BrushArmed)
                brush = UpdateBrush();
            else
                UpdatePicking();
        }
        DrawDecals(brush);
    }

    private bool IsAltDown => inputManager.Keyboard.IsDown(TheEngine.Input.Key.LeftAlt) || inputManager.Keyboard.IsDown(TheEngine.Input.Key.RightAlt);

    private void UpdatePicking()
    {
        if (inputManager.Mouse.HasJustClicked(MouseButton.Left) && PickSpawnUnderCursor() is { } spawn)
        {
            if (IsAltDown)
                UsePhaseOf(spawn);
            else
                Toggle(spawn);
            selection.SelectedSpawn.Value = spawn;
            interaction.UsePointerThisFrame();
        }

        if (inputManager.Mouse.HasJustClicked(MouseButton.Right))
            contextMenuItems = PickSpawnUnderCursor() is { } target ? BuildContextItems(target) : null;
    }

    private Vector3? UpdateBrush()
    {
        if (inputManager.Keyboard.JustPressed(TheEngine.Input.Key.Escape))
        {
            phases.BrushArmed = false;
            painting = false;
            return null;
        }

        if (raycastSystem.RaycastMouse(Collisions.COLLISION_MASK_STATIC)?.Item2 is not { } center)
            return null;

        if (inputManager.Mouse.HasJustClicked(MouseButton.Left))
        {
            painting = true;
            interaction.UsePointerThisFrame();
        }
        else if (!inputManager.Mouse.IsMouseDown(MouseButton.Left))
            painting = false;

        if (painting)
        {
            bool remove = IsAltDown;
            spawnsScratch.Clear();
            spawnsContainer.Spawns.GetChildren(spawnsScratch);
            foreach (var spawn in spawnsScratch)
            {
                if (spawn.WorldObject is not { } worldObject || !CanPick(spawn))
                    continue;
                var offset = worldObject.Position - center;
                if (offset.X * offset.X + offset.Y * offset.Y > BrushRadius * BrushRadius || MathF.Abs(offset.Z) > BrushMaxHeightDifference)
                    continue;
                if (pickedSet.Contains(spawn) == remove)
                    Toggle(spawn);
            }
            spawnsScratch.Clear();
        }
        return center;
    }

    private bool CanPick(SpawnInstance spawn) =>
        (spawn is CreatureSpawnInstance ? PickCreatures : PickGameObjects) && (phases.GhostOthers || spawn.IsVisibleInPhase(gamePhases));

    private void Toggle(SpawnInstance spawn)
    {
        if (pickedSet.Add(spawn))
            picked.Add(spawn);
        else
        {
            pickedSet.Remove(spawn);
            picked.Remove(spawn);
        }
    }

    public void ClearPicked()
    {
        picked.Clear();
        pickedSet.Clear();
    }

    public void PickAllOf(uint phase)
    {
        ClearPicked();
        spawnsScratch.Clear();
        spawnsContainer.Spawns.GetChildren(spawnsScratch);
        foreach (var spawn in spawnsScratch)
        {
            if ((spawn is CreatureSpawnInstance ? PickCreatures : PickGameObjects) && !phases.IsDefault(spawn.Phase) && phases.PhasesOf(spawn.Phase).Contains(phase))
                Toggle(spawn);
        }
        spawnsScratch.Clear();
    }

    private void UsePhaseOf(SpawnInstance spawn)
    {
        var of = phases.PhasesOf(spawn.Phase);
        if (of.Count == 0 || phases.IsDefault(spawn.Phase))
        {
            notifications.Notify(GameNotificationType.Info, "This spawn is in the default phase");
            return;
        }
        phases.WorkingPhase = of[0];
        notifications.Notify(GameNotificationType.Info, $"Editing phase {phases.NameOf(of[0])}");
    }

    public void MovePicked(SpawnPhase phase, string description)
    {
        phases.SetPhase(picked, phase, description);
        ClearPicked();
    }

    public void CopyPicked(uint phase)
    {
        var target = phases.Of(phase);
        editService.DuplicateSpawns(picked.Select(s => new SpawnDuplicateRequest(s is CreatureSpawnInstance, s.Guid, s.Entry,
            (int)gameContext.CurrentMapId, s.WorldObject?.Position ?? s.Position, OrientationOf(s), target)).ToArray(),
            $"Copy {picked.Count} spawns to phase {phase}");
        ClearPicked();
    }

    private static float OrientationOf(SpawnInstance spawn) => spawn switch
    {
        CreatureSpawnInstance creature => creature.Creature?.Orientation ?? creature.Orientation,
        GameObjectSpawnInstance gameObject => gameObject.Orientation,
        _ => 0
    };

    private SpawnInstance? PickSpawnUnderCursor()
    {
        var hit = renderManager.PickObject(inputManager.Mouse.NormalizedPosition);
        if (hit.IsEmpty())
            return null;
        hit = hit.GetRoot(entityManager);
        return entityManager.Exist(hit) && entityManager.HasManagedComponent<SpawnInstance>(hit) ? entityManager.GetManagedComponent<SpawnInstance>(hit) : null;
    }

    private List<(string, ICommand, object?)> BuildContextItems(SpawnInstance spawn)
    {
        ICommand Command(Action action) => new DelegateCommand(() =>
        {
            lock (menuActions)
                menuActions.Enqueue(action);
        });

        var items = new List<(string, ICommand, object?)>
        {
            (SpawnGroups.SpawnGroupEditorModule.DescribeSpawn(spawn), AlwaysDisabledCommand.Command, null),
            ("-", AlwaysDisabledCommand.Command, null),
            (pickedSet.Contains(spawn) ? "Remove from the picked spawns" : "Pick", Command(() => Toggle(spawn)), null)
        };
        if (!phases.IsDefault(spawn.Phase))
        {
            foreach (var phase in phases.PhasesOf(spawn.Phase))
            {
                items.Add(($"Edit phase {phases.NameOf(phase)}", Command(() => phases.WorkingPhase = phase), null));
                items.Add(($"Show only phase {phase}", Command(() => phases.ShowOnly(new[] { phase })), null));
            }
        }
        return items;
    }

    public IEnumerable<(string, ICommand, object?)>? GenerateContextMenu()
    {
        if (toolService.ActiveTool != SpawnEditorTool.Phase)
            return null;
        var items = contextMenuItems;
        contextMenuItems = null;
        return items;
    }

    private void DrawDecals(Vector3? brush)
    {
        int used = 0;
        if (brush is { } center)
            SetDecal(used++, center, BrushRadius, 15, BrushColor);
        foreach (var spawn in picked)
        {
            if (used >= MaxDecals)
                break;
            SetDecal(used++, spawn.WorldObject?.Position ?? spawn.Position, DecalRadius, DecalVerticalHalf, PickedColor);
        }
        DisableDecalsFrom(used);
    }

    private void SetDecal(int index, Vector3 position, float radius, float verticalHalf, Vector4 color)
    {
        while (decals.Count <= index)
        {
            var entity = entityManager.CreateEntity(entityManager.NewArchetype()
                .WithComponentData<LocalToWorld>()
                .WithComponentData<Decal>(), "Phase decal");
            ref var created = ref entityManager.GetComponent<Decal>(entity);
            created.Disabled = true;
            created.FadeAngleCos = 0.3f;
            created.Albedo = decalTexture;
            decals.Add(entity);
        }
        ref var decal = ref entityManager.GetComponent<Decal>(decals[index]);
        decal.Disabled = false;
        decal.Color = color;
        entityManager.GetComponent<LocalToWorld>(decals[index]).Matrix =
            Matrix.CreateScale(radius, radius, verticalHalf) * Matrix.CreateTranslation(position);
        enabledDecals = Math.Max(enabledDecals, index + 1);
    }

    private void DisableDecalsFrom(int index)
    {
        for (int i = index; i < enabledDecals; ++i)
            entityManager.GetComponent<Decal>(decals[i]).Disabled = true;
        enabledDecals = Math.Min(enabledDecals, index);
    }

    public void Render(float delta)
    {
    }

    public void RenderGUI()
    {
    }
}
