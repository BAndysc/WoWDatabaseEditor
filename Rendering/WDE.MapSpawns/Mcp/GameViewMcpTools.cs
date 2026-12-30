using System.ComponentModel;
using Prism.Events;
using WDE.Common.MPQ;
using WDE.Common.Services.Mcp;
using WDE.MapSpawns.Models;
using WDE.Module.Attributes;

namespace WDE.MapSpawns.Mcp;

// ---- shared DTOs ---------------------------------------------------------------------------------

public sealed class PositionDto
{
    public required float X { get; init; }
    public required float Y { get; init; }
    public required float Z { get; init; }

    public static PositionDto From(Vector3 v) => new() { X = v.X, Y = v.Y, Z = v.Z };
}

public sealed class SpawnEditStateDto
{
    [Description("True when there are unsaved pending spawn edits (spawn_save would write them).")]
    public required bool HasChanges { get; init; }
    public required bool CanUndo { get; init; }
    public required bool CanRedo { get; init; }
    [Description("Name of the operation spawn_undo would revert, null when the undo stack is empty.")]
    public string? NextUndo { get; init; }
    [Description("Name of the operation spawn_redo would re-apply, null when the redo stack is empty.")]
    public string? NextRedo { get; init; }
    [Description("Spawns queued for DELETE on the next spawn_save.")]
    public required int PendingDeleteCount { get; init; }
    [Description("Spawns created this session, pending until the next spawn_save.")]
    public required int NewSpawnCount { get; init; }
    [Description("The pending new spawns (guid allocated by the editor) - edit them with spawn_set_fields / spawn_move.")]
    public List<PendingSpawnDto>? NewSpawns { get; init; }

    public static SpawnEditStateDto From(IWorldSpawnEditService s) => new()
    {
        HasChanges = s.HasChanges,
        CanUndo = s.CanUndo,
        CanRedo = s.CanRedo,
        NextUndo = s.NextUndo,
        NextRedo = s.NextRedo,
        PendingDeleteCount = s.PendingDeletes.Count,
        NewSpawnCount = s.NewSpawns.Count,
        NewSpawns = s.NewSpawns.Count == 0 ? null : s.NewSpawns.Select(n => new PendingSpawnDto
        {
            IsCreature = n.IsCreature,
            Guid = n.Guid,
            Entry = n.Entry,
            Map = n.Map,
            X = n.Position.X,
            Y = n.Position.Y,
            Z = n.Position.Z
        }).ToList()
    };
}

public sealed class PendingSpawnDto
{
    public required bool IsCreature { get; init; }
    public required uint Guid { get; init; }
    public required uint Entry { get; init; }
    public required int Map { get; init; }
    public required float X { get; init; }
    public required float Y { get; init; }
    public required float Z { get; init; }
}

public sealed class FrameTimesDto
{
    [Description("Whole frame, waiting included: capped by vsync and the background fps limit.")]
    public required float FrameMs { get; init; }
    [Description("CPU time of the game logic (modules, animations, replay).")]
    public required float UpdateMs { get; init; }
    [Description("CPU time of rendering, without the waits.")]
    public required float RenderMs { get; init; }
    [Description("Time spent waiting for the GPU and the display.")]
    public required float WaitMs { get; init; }
    public required int DrawCalls { get; init; }
    [Description("Bytes which the game thread allocated in a frame, in the game logic and in rendering (the GUI included). Should be close to zero.")]
    public int UpdateAllocatedBytes { get; init; }
    public int RenderAllocatedBytes { get; init; }
    [Description("Textures and materials which are alive, and the megabytes of the textures. They go up and down with what is around the camera; numbers which only grow from place to place mean a leak.")]
    public int Textures { get; init; }
    public int TextureMegabytes { get; init; }
    public int Materials { get; init; }
    [Description("Length of the buffer of bones of animated models. As with the textures: it must not only grow.")]
    public int AnimationBones { get; init; }
    [Description("Megabytes of the buffers of the GPU (meshes, instances, animations) and of the unmanaged memory of the entities, and megabytes of the managed heap.")]
    public int BufferMegabytes { get; init; }
    [Description("Megabytes taken from the driver for textures and buffers, with the empty places between them.")]
    public int ReservedGpuMegabytes { get; init; }
    public int EntityMegabytes { get; init; }
    public int ManagedMegabytes { get; init; }
}

// ---- game_view_status ----------------------------------------------------------------------------

public sealed class GameViewStatusOutput
{
    [Description("True when the 3D game view is open and its game loop is running.")]
    public required bool IsRunning { get; init; }
    [Description("False when the folder of the game client is not set in the settings, or is not there now (e.g. on a disk which is not connected). The 3D view can't be opened then.")]
    public required bool IsClientFound { get; init; }
    [Description("Currently loaded map id, null when the 3D view is not running.")]
    public int? MapId { get; init; }
    [Description("Current camera position (WoW world coordinates), null when the 3D view is not running.")]
    public PositionDto? CameraPosition { get; init; }
    [Description("Average times of the last frames, null when the 3D view is not running.")]
    public FrameTimesDto? FrameTimes { get; init; }
    [Description("True when the spawn-edit bridge answers, i.e. the spawn_* editing tools are usable.")]
    public required bool SpawnEditingAvailable { get; init; }
    [Description("Pending spawn-edit state, null when spawn editing is unavailable.")]
    public SpawnEditStateDto? EditState { get; init; }
}

[AutoRegister]
[SingleInstance]
public class GameViewStatusTool : McpTool<EmptyInput, GameViewStatusOutput>
{
    private readonly Lazy<IEventAggregator> eventAggregator;
    private readonly Lazy<McpSpawnEditGateway> gateway;
    private readonly Lazy<IMpqService> mpqService;

    public GameViewStatusTool(Lazy<IEventAggregator> eventAggregator, Lazy<McpSpawnEditGateway> gateway, Lazy<IMpqService> mpqService)
    {
        this.mpqService = mpqService;
        this.eventAggregator = eventAggregator;
        this.gateway = gateway;
    }

    public override string Name => "game_view_status";
    public override string Description => "Reports the state of the editor's 3D game view: whether it is running, the loaded map id, the camera position, the frame times and the pending spawn-edit state (unsaved changes, undo/redo, pending deletes, new spawns). Call this before other game_view/spawn tools to know what is possible.";

    protected override async Task<GameViewStatusOutput> Execute(EmptyInput input, CancellationToken token)
    {
        var request = new GameViewInfoRequest();
        eventAggregator.Value.GetEvent<GameViewInfoRequestedEvent>().Publish(request);
        var (running, info) = await McpAwait.WaitFor(request.Result.Task, 1500, token);

        var available = await gateway.Value.WaitForAvailability(500, token);
        var service = gateway.Value.Service;
        return new GameViewStatusOutput
        {
            IsRunning = running,
            IsClientFound = running || mpqService.Value.IsConfigured(),
            MapId = info?.MapId,
            CameraPosition = info == null ? null : PositionDto.From(info.CameraPosition),
            FrameTimes = info?.FrameTimes,
            SpawnEditingAvailable = available,
            EditState = available ? SpawnEditStateDto.From(service) : null
        };
    }
}

// ---- camera_fly_to -------------------------------------------------------------------------------

public sealed class CameraFlyToInput
{
    [Description("Map id to show; when it differs from the currently loaded map, the view switches maps first.")]
    public required int Map { get; set; }
    [Description("Target X (WoW world coordinates). X, Y and Z can be left out together: then the map is only opened, with the camera at the place where the view puts it by itself (the middle of the map).")]
    public float? X { get; set; }
    [Description("Target Y (WoW world coordinates).")]
    public float? Y { get; set; }
    [Description("Target Z (WoW world coordinates).")]
    public float? Z { get; set; }
    [Description("True (default) = smoothly fly/frame the target like the editor's own 'fly camera here'; false = land exactly on the position, instantly. A map switch always uses the fly-here framing.")]
    public bool Fly { get; set; } = true;
    [Description("Optional point to look at: when all three are given (same map), the camera lands exactly at X/Y/Z aimed at this point - use it to frame a view.")]
    public float? LookAtX { get; set; }
    [Description("See LookAtX.")]
    public float? LookAtY { get; set; }
    [Description("See LookAtX.")]
    public float? LookAtZ { get; set; }
}

public sealed class CameraFlyToOutput
{
    public required bool MapChanged { get; init; }
    public required string Message { get; init; }
}

[AutoRegister]
[SingleInstance]
public class CameraFlyToTool : McpTool<CameraFlyToInput, CameraFlyToOutput>
{
    private readonly Lazy<IEventAggregator> eventAggregator;
    private readonly Lazy<WDE.MapRenderer.IGameView> gameView;

    public CameraFlyToTool(Lazy<IEventAggregator> eventAggregator, Lazy<WDE.MapRenderer.IGameView> gameView)
    {
        this.eventAggregator = eventAggregator;
        this.gameView = gameView;
    }

    public override string Name => "camera_fly_to";
    public override string Description => "Moves the 3D view camera to a world position, switching the loaded map first when needed. Opens the 3D game view when it is not open (like opening it from the menu), then moves there. Only moves the camera - nothing is modified in the database.";
    public override bool Mutating => true;

    private CameraFlyToRequest Publish(CameraFlyToInput input)
    {
        var request = new CameraFlyToRequest
        {
            Map = input.Map,
            Position = input.X is { } x && input.Y is { } y && input.Z is { } z ? new Vector3(x, y, z) : null,
            Fly = input.Fly,
            LookAt = input.LookAtX is { } lx && input.LookAtY is { } ly && input.LookAtZ is { } lz ? new Vector3(lx, ly, lz) : null
        };
        eventAggregator.Value.GetEvent<CameraFlyToRequestedEvent>().Publish(request);
        return request;
    }

    protected override async Task<CameraFlyToOutput> Execute(CameraFlyToInput input, CancellationToken token)
    {
        bool hasPlace = input.X.HasValue && input.Y.HasValue && input.Z.HasValue;
        if (!hasPlace && (input.X.HasValue || input.Y.HasValue || input.Z.HasValue))
            throw new McpToolException("Give all of x, y and z, or none of them.");
        var request = Publish(input);
        var (completed, mapChanged) = await McpAwait.WaitFor(request.Done.Task, 1000, token);
        bool opened = false;
        if (!completed)
        {
            // nobody answered: the 3D view is closed - open it like the menu does and ask again until the started
            // view takes the request (right after start it is not listening yet)
            if (await gameView.Value.Open() is not { } game)
                throw new McpToolException("The 3D game view can't be opened: the editor told the user why (most likely the WoW folder is not set in the settings).");
            if (!await game.WaitForInitialized)
                throw new McpToolException("The 3D game view failed to start: the editor told the user why.");
            opened = true;
            var deadline = DateTime.UtcNow.AddSeconds(60);
            while (!completed && DateTime.UtcNow < deadline)
            {
                request = Publish(input);
                (completed, mapChanged) = await McpAwait.WaitFor(request.Done.Task, 1000, token);
            }
            if (!completed)
                throw new McpToolException("The 3D game view was opened but did not take the camera request within 60 s - check game_view_status.");
        }
        return new CameraFlyToOutput
        {
            MapChanged = mapChanged,
            Message = (opened ? "Opened the 3D game view. " : "") + (!hasPlace
                ? mapChanged ? $"Switching to map {input.Map}; the camera will be in the middle of it once the map loads." : $"Map {input.Map} is already open; the camera was not moved."
                : mapChanged
                ? $"Switching to map {input.Map}; the camera will be placed at ({input.X}, {input.Y}, {input.Z}) once the map loads."
                : $"Camera relocated to ({input.X}, {input.Y}, {input.Z}).")
        };
    }
}

// ---- game_view_screenshot ------------------------------------------------------------------------

public sealed class GameViewScreenshotInput
{
    [Description("Directory to save the png files into; omitted = the system temp directory.")]
    public string? Directory { get; set; }
    [Description("True (default) = also save the whole 3D window (the scene with toolbars, inspector, names and docked panels) as a second png.")]
    public bool IncludeGui { get; set; } = true;
}

public sealed class McpRect
{
    public int X { get; init; }
    public int Y { get; init; }
    public int Width { get; init; }
    public int Height { get; init; }
}

public sealed class GameViewScreenshotOutput
{
    [Description("Png with the 3D scene of the last rendered frame (without the in-view gui).")]
    public required string SceneFile { get; init; }
    [Description("Png with the whole 3D window of the same frame: the scene and all gui drawn over and around it. Null when not requested. Look at this one to see what the user sees.")]
    public string? GuiFile { get; init; }
    [Description("Where the scene is inside the gui image, in gui pixels.")]
    public McpRect? SceneRectInGui { get; init; }
}

[AutoRegister]
[SingleInstance]
public class GameViewScreenshotTool : McpTool<GameViewScreenshotInput, GameViewScreenshotOutput>
{
    private readonly Lazy<IEventAggregator> eventAggregator;

    public GameViewScreenshotTool(Lazy<IEventAggregator> eventAggregator)
    {
        this.eventAggregator = eventAggregator;
    }

    public override string Name => "game_view_screenshot";
    public override string Description => "Saves what the 3D game view currently shows to png files (the 3D scene alone and the whole 3D window with its gui) and returns their paths. Requires the 3D game view to be open. Use it to SEE the result of camera_fly_to or of the spawn_* tools.";

    protected override async Task<GameViewScreenshotOutput> Execute(GameViewScreenshotInput input, CancellationToken token)
    {
        var directory = string.IsNullOrEmpty(input.Directory) ? Path.GetTempPath() : input.Directory;
        System.IO.Directory.CreateDirectory(directory);
        var name = "wde_game_view_" + DateTime.Now.ToString("yyyyMMdd_HHmmss_fff");
        var request = new GameViewScreenshotRequest
        {
            SceneFile = Path.Combine(directory, name + ".png"),
            GuiFile = input.IncludeGui ? Path.Combine(directory, name + "_gui.png") : null
        };
        eventAggregator.Value.GetEvent<GameViewScreenshotRequestedEvent>().Publish(request);
        var (completed, _) = await McpAwait.WaitFor(request.Done.Task, 5000, token);
        if (!completed)
            throw new McpToolException("The 3D game view is not open - open it (load a map in the editor's 3D view) before taking a screenshot.");
        return new GameViewScreenshotOutput
        {
            SceneFile = request.SceneFile,
            GuiFile = request.GuiFile,
            SceneRectInGui = request.SceneRectInGui is { } r ? new McpRect { X = r.X, Y = r.Y, Width = r.Width, Height = r.Height } : null
        };
    }
}

// ---- spawn_selected ------------------------------------------------------------------------------

public sealed class SelectedSpawnDto
{
    [Description("\"creature\" or \"gameobject\".")]
    public required string Kind { get; init; }
    public required uint Guid { get; init; }
    public required uint Entry { get; init; }
    [Description("Template name of the spawned creature/gameobject.")]
    public required string Name { get; init; }
    public required int Map { get; init; }
    public required PositionDto Position { get; init; }
    public required float Orientation { get; init; }
    [Description("True when the spawn is queued for DELETE on the next spawn_save.")]
    public required bool PendingDelete { get; init; }
    [Description("Everything that can appear on the spawn when it is not always the same. Entry is the one which is shown.")]
    public IReadOnlyList<SpawnCandidate>? Candidates { get; init; }
}

public sealed class SpawnSelectedOutput
{
    [Description("False when nothing is selected in the 3D view (spawn is null then).")]
    public required bool Selected { get; init; }
    public SelectedSpawnDto? Spawn { get; init; }
}

[AutoRegister]
[SingleInstance]
public class SpawnSelectedTool : McpTool<EmptyInput, SpawnSelectedOutput>
{
    private readonly Lazy<IEventAggregator> eventAggregator;
    private readonly Lazy<McpSpawnEditGateway> gateway;

    public SpawnSelectedTool(Lazy<IEventAggregator> eventAggregator, Lazy<McpSpawnEditGateway> gateway)
    {
        this.eventAggregator = eventAggregator;
        this.gateway = gateway;
    }

    public override string Name => "spawn_selected";
    public override string Description => "Returns the creature/gameobject spawn currently selected in the 3D game view (guid, entry, name, map, position), or selected=false when nothing is selected. Requires the 3D game view to be open.";

    protected override async Task<SpawnSelectedOutput> Execute(EmptyInput input, CancellationToken token)
    {
        var request = new SelectedSpawnRequest();
        eventAggregator.Value.GetEvent<SelectedSpawnRequestedEvent>().Publish(request);
        var (completed, info) = await McpAwait.WaitFor(request.Result.Task, 3000, token);
        if (!completed)
            throw new McpToolException("The 3D game view is not open - open it (load a map in the editor's 3D view) to inspect the selection.");
        if (info == null)
            return new SpawnSelectedOutput { Selected = false };

        // give the lazily-built edit client a beat to receive the bridge's state, so PendingDelete
        // is read from real state, not the empty pre-handshake snapshot
        await gateway.Value.WaitForAvailability(500, token);
        return new SpawnSelectedOutput
        {
            Selected = true,
            Spawn = new SelectedSpawnDto
            {
                Kind = info.IsCreature ? "creature" : "gameobject",
                Guid = info.Guid,
                Entry = info.Entry,
                Name = info.Name,
                Map = info.MapId,
                Position = PositionDto.From(info.Position),
                Orientation = info.Orientation,
                PendingDelete = gateway.Value.Service.IsPendingDelete(info.IsCreature, info.Guid),
                Candidates = info.Candidates
            }
        };
    }
}

// ---- spawn_select ------------------------------------------------------------------------------

public sealed class SpawnSelectInput
{
    [Description("true = creature, false = gameobject")]
    public bool IsCreature { get; init; } = true;

    [Description("Spawn guid (must be a spawn of the map loaded in the 3D view)")]
    public uint Guid { get; init; }

    [Description("Move the camera to the spawn (default true)")]
    public bool FlyTo { get; init; } = true;

    [Description("Optionally switch the active 3D tool first: Select, Waypoint, Formation, SpawnGroup, Pool, Graveyard, SpellTarget, CreatureLink, AreaTrigger")]
    public string? Tool { get; init; }

    [Description("Creatures only: open the creature's waypoint path in the waypoint editor, like the context menu's 'Edit waypoints'")]
    public bool EditWaypoints { get; init; }
}

[AutoRegister]
[SingleInstance]
public class SpawnSelectTool : McpTool<SpawnSelectInput, SelectedSpawnDto>
{
    private readonly Lazy<IEventAggregator> eventAggregator;

    public SpawnSelectTool(Lazy<IEventAggregator> eventAggregator)
    {
        this.eventAggregator = eventAggregator;
    }

    public override string Name => "spawn_select";
    public override string Description => "Selects a creature/gameobject spawn in the 3D view (like clicking it), optionally flying the camera to it and switching the active tool (e.g. 'Waypoint' shows and edits the selected creature's path). The spawn must be on the map loaded in the 3D view - use camera_fly_to to switch maps first.";
    public override bool Mutating => true;

    protected override async Task<SelectedSpawnDto> Execute(SpawnSelectInput input, CancellationToken token)
    {
        SpawnEditorTool? tool = null;
        if (!string.IsNullOrWhiteSpace(input.Tool))
        {
            if (!Enum.TryParse<SpawnEditorTool>(input.Tool, true, out var parsed))
                throw new McpToolException($"Unknown tool '{input.Tool}'. Tools: {string.Join(", ", Enum.GetNames<SpawnEditorTool>())}");
            tool = parsed;
        }
        var request = new SpawnSelectRequest { IsCreature = input.IsCreature, Guid = input.Guid, FlyTo = input.FlyTo, Tool = tool, EditWaypoints = input.EditWaypoints };
        eventAggregator.Value.GetEvent<SpawnSelectRequestedEvent>().Publish(request);
        var (completed, selected) = await McpAwait.WaitFor(request.Result.Task, 5000, token);
        if (!completed)
            throw new McpToolException("The 3D game view is not open - open it (load a map in the editor's 3D view) first.");
        if (selected == null)
            throw new McpToolException($"No {(input.IsCreature ? "creature" : "gameobject")} with guid {input.Guid} is loaded on the map shown in the 3D view.");
        return new SelectedSpawnDto
        {
            Kind = selected.IsCreature ? "creature" : "gameobject",
            Guid = selected.Guid,
            Entry = selected.Entry,
            Name = selected.Name,
            Map = selected.MapId,
            Position = PositionDto.From(selected.Position),
            Orientation = selected.Orientation,
            PendingDelete = false,
            Candidates = selected.Candidates
        };
    }
}
