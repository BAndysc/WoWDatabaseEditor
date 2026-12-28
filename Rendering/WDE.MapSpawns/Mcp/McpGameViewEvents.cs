using WDE.MapSpawns.Models;
using Prism.Events;

namespace WDE.MapSpawns.Mcp;

// UI -> game request events for the MCP tools. This mirrors WorldSpawnEditEvents (game -> UI bridge)
// in the opposite direction: an MCP tool (UI thread) publishes a request carrying a
// TaskCompletionSource, the game-side McpGameViewBridge dequeues it on the game loop (game state
// must never be touched from the UI thread) and completes it. When no game view is running nobody
// answers, so callers await with a timeout and report a clean "3D view is not open" error.

/// <summary>Snapshot of the running game view, taken on the game loop.</summary>
public sealed class GameViewInfo
{
    public required int MapId { get; init; }
    public required Vector3 CameraPosition { get; init; }
    public required FrameTimesDto FrameTimes { get; init; }
}

public sealed class GameViewInfoRequest
{
    public TaskCompletionSource<GameViewInfo> Result { get; } =
        new(TaskCreationOptions.RunContinuationsAsynchronously);
}

public sealed class GameViewInfoRequestedEvent : PubSubEvent<GameViewInfoRequest> { }

/// <summary>Teleport/fly the camera, switching the loaded map first when it differs.</summary>
public sealed class CameraFlyToRequest
{
    /// <summary>Optional point to look at (the camera lands exactly at Position, aimed at it).</summary>
    public Vector3? LookAt { get; init; }
    public required int Map { get; init; }
    /// <summary>null = only open the map, the camera goes where the view puts it</summary>
    public required Vector3? Position { get; init; }
    /// <summary>True = glide/frame the target ("fly camera here"), false = land exactly, instantly.
    /// A map switch always uses the fly-here framing (that is what <c>SetMap</c> does).</summary>
    public required bool Fly { get; init; }
    /// <summary>Completed on the game loop once the relocation was applied; the value tells whether
    /// a map switch was needed.</summary>
    public TaskCompletionSource<bool> Done { get; } =
        new(TaskCreationOptions.RunContinuationsAsynchronously);
}

public sealed class CameraFlyToRequestedEvent : PubSubEvent<CameraFlyToRequest> { }

/// <summary>The currently selected spawn, extracted on the game loop.</summary>
public sealed class SelectedSpawnInfo
{
    public required bool IsCreature { get; init; }
    public required uint Guid { get; init; }
    public required uint Entry { get; init; }
    public required string Name { get; init; }
    public required int MapId { get; init; }
    public required Vector3 Position { get; init; }
    public required float Orientation { get; init; }
    /// <summary>True when the spawn currently has a live world instance (model loaded).</summary>
    public required bool IsSpawnedInWorld { get; init; }
    /// <summary>Everything that can appear on the spawn, null when it is always the same. Entry is the one which is shown.</summary>
    public IReadOnlyList<SpawnCandidate>? Candidates { get; init; }
}

public sealed class SelectedSpawnRequest
{
    /// <summary>Null result = the game view is running but nothing is selected.</summary>
    public TaskCompletionSource<SelectedSpawnInfo?> Result { get; } =
        new(TaskCreationOptions.RunContinuationsAsynchronously);
}

public sealed class SelectedSpawnRequestedEvent : PubSubEvent<SelectedSpawnRequest> { }

/// <summary>Saves the last rendered frame of the game view to png files, on the game loop.</summary>
public sealed class GameViewScreenshotRequest
{
    /// <summary>The 3D scene (without the in-view gui).</summary>
    public required string SceneFile { get; init; }
    /// <summary>The whole 3D window: the scene with all gui, null = don't save.</summary>
    public string? GuiFile { get; init; }
    /// <summary>Set on the game loop: where the scene is drawn inside the gui file (x, y, width, height).</summary>
    public (int X, int Y, int Width, int Height)? SceneRectInGui { get; set; }
    public TaskCompletionSource<bool> Done { get; } =
        new(TaskCreationOptions.RunContinuationsAsynchronously);
}

public sealed class GameViewScreenshotRequestedEvent : PubSubEvent<GameViewScreenshotRequest> { }

/// <summary>spawn_select: select a loaded spawn by guid (optionally fly to it and switch the active tool).</summary>
public sealed class SpawnSelectRequest
{
    public bool IsCreature { get; init; }
    public uint Guid { get; init; }
    public bool FlyTo { get; init; }
    public SpawnEditorTool? Tool { get; init; }
    public bool EditWaypoints { get; init; }
    /// <summary>Only tell where the spawn is, nothing is selected.</summary>
    public bool OnlyFind { get; init; }
    /// <summary>null = not found among the spawns loaded on the current map</summary>
    public TaskCompletionSource<SelectedSpawnInfo?> Result { get; } =
        new(TaskCreationOptions.RunContinuationsAsynchronously);
}

public sealed class SpawnSelectRequestedEvent : PubSubEvent<SpawnSelectRequest> { }
