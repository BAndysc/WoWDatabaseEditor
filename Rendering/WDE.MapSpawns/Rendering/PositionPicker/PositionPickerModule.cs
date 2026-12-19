using Hexa.NET.ImGui;
using TheEngine;
using TheEngine.Interfaces;
using TheEngine.PhysicsSystem;
using TheMaths;
using WDE.Common.Services;
using WDE.MapRenderer;
using WDE.MapRenderer.Managers;
using WDE.MapRenderer.Managers.Entities;
using WDE.MapSpawns.Models;
using WDE.MapSpawns.PositionPicker;
using WDE.Module.Attributes;
using MouseButton = TheEngine.Input.MouseButton;

namespace WDE.MapSpawns.Rendering.PositionPicker;

/// <summary>
/// The 3D half of <see cref="WorldPositionPickerService"/>: while a pick is pending it arms the
/// <see cref="SpawnEditorTool.PositionPick"/> tool, shows where the pick would land under the cursor
/// and answers with the clicked point (click-drag sets the facing). The camera keeps working as usual.
/// Leaving the tool (Esc, a tool hotkey, the toolbar) cancels the pick. Registered first among the map
/// modules, so the pick click never also selects a spawn.
/// </summary>
[AutoRegister]
public sealed class PositionPickerModule : IGameModule, IInspectorSection
{
    private const float FacingDeadZone = 0.6f; // yards the cursor must move while held before it sets a facing

    private readonly WorldPositionPickerService service;
    private readonly Engine engine;
    private readonly IGameContext gameContext;
    private readonly ISpawnEditorToolService toolService;
    private readonly IWorldInteractionService interaction;
    private readonly IInputManager inputManager;
    private readonly IGameViewOverlayService overlays;
    private readonly RaycastSystem raycastSystem;
    private readonly LoadingManager loadingManager;

    private PendingPositionPick? active;
    private SpawnEditorTool previousTool = SpawnEditorTool.Select;
    private Vector3? hover;
    private bool pressing;
    private Vector3 anchor;
    private float orientation;
    private bool hasOrientation;

    // where the request wants the camera; applied once the view is done loading (a camera moved while the
    // freshly opened view still loads its first map is put back by that load)
    private bool travelPending;
    private int travelMap;
    private Vector3? travelTo;
    private int framesArmed;

    public object? ViewModel => null;

    public PositionPickerModule(WorldPositionPickerService service,
        Engine engine,
        IGameContext gameContext,
        ISpawnEditorToolService toolService,
        IWorldInteractionService interaction,
        IInputManager inputManager,
        IGameViewOverlayService overlays,
        RaycastSystem raycastSystem,
        LoadingManager loadingManager)
    {
        this.loadingManager = loadingManager;
        this.service = service;
        this.engine = engine;
        this.gameContext = gameContext;
        this.toolService = toolService;
        this.interaction = interaction;
        this.inputManager = inputManager;
        this.overlays = overlays;
        this.raycastSystem = raycastSystem;
    }

    public void Initialize() => overlays.SetSection(SpawnEditorTool.PositionPick, this);

    public void Dispose()
    {
        // the 3D view closed mid-pick: the editor waiting for the answer gets a cancel
        active?.Cancel();
        active = null;
        overlays.SetSection(SpawnEditorTool.PositionPick, null);
    }

    public void Update(float delta)
    {
        var pick = service.Pending;
        if (pick != active)
        {
            if (active != null)
                Disarm(restoreTool: pick == null);
            if (pick != null && !pick.Result.Task.IsCompleted)
                Arm(pick);
        }

        if (active == null)
            return;

        if (active.Result.Task.IsCompleted)
        {
            Disarm(restoreTool: true);
            return;
        }

        // the user left the tool (Esc, a number key, the toolbar): that's a cancel
        if (toolService.ActiveTool != SpawnEditorTool.PositionPick)
        {
            active.Cancel();
            Disarm(restoreTool: false);
            return;
        }

        framesArmed++;
        if (travelPending && framesArmed > 10 && !loadingManager.EssentialLoadingInProgress)
        {
            if (travelMap != gameContext.CurrentMapId)
            {
                // another map: load it there first (that lands exactly on the point), frame it once loaded
                gameContext.SetMap(travelMap, travelTo);
                framesArmed = 0;
            }
            else
            {
                travelPending = false;
                // stand a few yards back so the point is in view, not under the camera
                if (travelTo.HasValue)
                    gameContext.CameraManager.Relocate(travelTo.Value, flyHere: true);
            }
        }

        hover = null;
        if (!engine.GameView.IsPointerOverOverlay || pressing)
        {
            var ray = engine.CameraManager.MainCamera.NormalizedScreenPointToRay(inputManager.Mouse.NormalizedPosition);
            var hit = raycastSystem.Raycast(ray, null, false, Collisions.COLLISION_MASK_STATIC);
            hover = hit?.Item2;
        }

        if (!pressing)
        {
            if (hover.HasValue && inputManager.Mouse.HasJustClicked(MouseButton.Left) &&
                !engine.GameView.IsPointerOverOverlay && !interaction.IsCaptured)
            {
                interaction.UsePointerThisFrame(); // the click must not also select a spawn below
                pressing = true;
                anchor = hover.Value;
                hasOrientation = false;
                orientation = active.Request.InitialOrientation ?? 0;
            }
            return;
        }

        // button held: dragging away from the point sets the facing (like placing a spawn)
        interaction.UsePointerThisFrame();
        if (active.Request.WithOrientation && hover.HasValue)
        {
            var toCursor = hover.Value - anchor;
            if (toCursor.X * toCursor.X + toCursor.Y * toCursor.Y > FacingDeadZone * FacingDeadZone)
            {
                orientation = NormalizeAngle(MathF.Atan2(toCursor.Y, toCursor.X));
                hasOrientation = true;
            }
        }

        if (!inputManager.Mouse.RawIsMouseDown(MouseButton.Left))
        {
            pressing = false;
            active.Result.TrySetResult(new PickedWorldPosition(gameContext.CurrentMapId,
                anchor.X, anchor.Y, anchor.Z, orientation, hasOrientation));
            Disarm(restoreTool: true);
        }
    }

    private void Arm(PendingPositionPick pick)
    {
        active = pick;
        pressing = false;
        hover = null;
        previousTool = toolService.ActiveTool == SpawnEditorTool.PositionPick ? SpawnEditorTool.Select : toolService.ActiveTool;
        toolService.ActiveTool = SpawnEditorTool.PositionPick;

        // start where the value is now (when there is one), on its map
        var request = pick.Request;
        travelTo = request.Initial is { } i && (i.X != 0 || i.Y != 0 || i.Z != 0) && (request.MapId.HasValue || pick.ViewWasOpen)
            ? new Vector3(i.X, i.Y, i.Z)
            : null;
        travelMap = request.MapId ?? gameContext.CurrentMapId;
        travelPending = travelTo.HasValue || travelMap != gameContext.CurrentMapId;
        framesArmed = 0;
        orientation = request.InitialOrientation ?? 0;
        hasOrientation = false;
    }

    private void Disarm(bool restoreTool)
    {
        active = null;
        pressing = false;
        hover = null;
        if (restoreTool && toolService.ActiveTool == SpawnEditorTool.PositionPick)
            toolService.ActiveTool = previousTool;
    }

    private static float NormalizeAngle(float rad) => rad < 0 ? rad + MathF.Tau : rad;

    // ---- inspector section + hint bar ---------------------------------------------------------

    public string Title => string.IsNullOrEmpty(active?.Request.Title) ? "Pick a position" : $"Pick: {active!.Request.Title}";

    public string? Hints
    {
        get
        {
            if (active == null)
                return null;
            if (pressing)
                return active.Request.WithOrientation
                    ? $"Release to pick · drag to set the facing ({MathUtil.RadiansToDegrees(orientation):0}°)"
                    : "Release to pick";
            return active.Request.WithOrientation
                ? "Click to pick the position · click-drag: set the facing · Esc: cancel"
                : "Click to pick the position · Esc: cancel";
        }
    }

    public void DrawContent()
    {
        if (active == null)
            return;
        var p = pressing ? anchor : hover;
        if (p is { } pos)
            ImGui.TextUnformatted($"X {pos.X:0.###}   Y {pos.Y:0.###}   Z {pos.Z:0.###}");
        else
            ImGui.TextDisabled("Point at the ground or an object"u8);
        if (pressing && active.Request.WithOrientation)
            ImGui.TextUnformatted(hasOrientation ? $"Facing {orientation:0.###} rad ({MathUtil.RadiansToDegrees(orientation):0}°)" : "Facing: unchanged");
        ImGui.Spacing();
        if (ImGui.Button("Cancel"u8))
            active.Cancel();
    }

    // ---- the "this is where it goes" marker ----------------------------------------------------

    public void RenderGUI()
    {
        if (active == null)
            return;
        Vector3? at = pressing ? anchor : hover;
        if (at is not { } point)
            return;

        if (!ImGui.Begin("3D"u8))
        {
            ImGui.End();
            return;
        }

        var camera = engine.CameraManager.MainCamera;
        var viewProj = camera.ViewMatrix * camera.ProjectionMatrix;
        var view = engine.GameView.ViewRect;
        var dl = ImGui.GetWindowDrawList();

        System.Numerics.Vector2? Project(Vector3 world)
        {
            var clip = Vector4.Transform(new Vector4(world.X, world.Y, world.Z, 1f), viewProj);
            if (clip.W <= 0)
                return null;
            float nx = (clip.X / clip.W + 1f) * 0.5f;
            float ny = 1f - (clip.Y / clip.W + 1f) * 0.5f;
            return new System.Numerics.Vector2(view.X + nx * view.Width, view.Y + ny * view.Height);
        }

        uint accent = ImGui.ColorConvertFloat4ToU32(new System.Numerics.Vector4(1.0f, 0.78f, 0.2f, 0.95f));
        uint fill = ImGui.ColorConvertFloat4ToU32(new System.Numerics.Vector4(1.0f, 0.78f, 0.2f, 0.18f));
        uint shadow = ImGui.ColorConvertFloat4ToU32(new System.Numerics.Vector4(0, 0, 0, 0.6f));

        // a ring lying on the ground (1 yard) so the depth reads right, a pin standing up from it
        const int segments = 32;
        var ring = new System.Numerics.Vector2[segments];
        bool ringOk = true;
        for (int i = 0; i < segments; ++i)
        {
            float a = i / (float)segments * MathF.Tau;
            if (Project(point + new Vector3(MathF.Cos(a), MathF.Sin(a), 0.05f)) is { } s)
                ring[i] = s;
            else
                ringOk = false;
        }
        if (ringOk)
        {
            unsafe
            {
                fixed (System.Numerics.Vector2* ptr = ring)
                {
                    dl.AddConvexPolyFilled(ptr, segments, fill);
                    dl.AddPolyline(ptr, segments, accent, ImDrawFlags.Closed, 2f);
                }
            }
        }

        if (Project(point) is { } basePt && Project(point + new Vector3(0, 0, 2.5f)) is { } topPt)
        {
            dl.AddLine(basePt, topPt, shadow, 4f);
            dl.AddLine(basePt, topPt, accent, 2f);
            dl.AddCircleFilled(topPt, 5f, accent);

            // the facing: an arrow along the ground
            if (active.Request.WithOrientation && (hasOrientation || active.Request.InitialOrientation.HasValue))
            {
                var dir = new Vector3(MathF.Cos(orientation), MathF.Sin(orientation), 0);
                if (Project(point + dir * 2.2f + new Vector3(0, 0, 0.05f)) is { } tip &&
                    Project(point + dir * 1.6f + new Vector3(-dir.Y, dir.X, 0) * 0.35f + new Vector3(0, 0, 0.05f)) is { } wingL &&
                    Project(point + dir * 1.6f - new Vector3(-dir.Y, dir.X, 0) * 0.35f + new Vector3(0, 0, 0.05f)) is { } wingR)
                {
                    dl.AddLine(basePt, tip, accent, 2.5f);
                    dl.AddTriangleFilled(tip, wingL, wingR, accent);
                }
            }

            var label = $"{point.X:0.##}  {point.Y:0.##}  {point.Z:0.##}";
            var labelPos = topPt + new System.Numerics.Vector2(10, -8);
            dl.AddText(labelPos + new System.Numerics.Vector2(1, 1), shadow, label);
            dl.AddText(labelPos, accent, label);
        }

        ImGui.End();
    }
}
