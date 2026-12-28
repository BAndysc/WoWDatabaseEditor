using System.Collections.Concurrent;
using Prism.Events;
using WDE.MapRenderer;
using WDE.MapRenderer.Managers;
using WDE.MapSpawns.Models;
using WDE.MapSpawns.ViewModels;

namespace WDE.MapSpawns.Mcp;

/// <summary>
/// The game-side answering half of the MCP game-view tools: a game module (one instance per game
/// session, registered by <see cref="MapSpawnsModule"/>) that subscribes to the global request
/// events, parks the requests in queues and serves them on the game loop, where touching
/// <see cref="IGameContext"/> / the selection service is legal. While no game runs, no instance
/// exists, requests stay unanswered and the tools time out into a clean error.
/// </summary>
public class McpGameViewBridge : IGameModule
{
    private readonly IGameContext gameContext;
    private readonly ISpawnSelectionService spawnSelectionService;
    private readonly IEventAggregator eventAggregator;
    private readonly List<SubscriptionToken> subscriptions = new();

    private readonly ConcurrentQueue<GameViewInfoRequest> infoRequests = new();
    private readonly ConcurrentQueue<CameraFlyToRequest> flyToRequests = new();
    private readonly ConcurrentQueue<SelectedSpawnRequest> selectionRequests = new();
    private readonly ConcurrentQueue<SpawnSelectRequest> selectRequests = new();
    private readonly ConcurrentQueue<GameViewScreenshotRequest> screenshotRequests = new();

    public object? ViewModel => null;

    private readonly ISpawnsContainer spawnsContainer;
    private readonly ISpawnEditorToolService toolService;
    private readonly Models.Waypoints.IWaypointEditorService waypointService;

    public McpGameViewBridge(IGameContext gameContext,
        ISpawnSelectionService spawnSelectionService,
        IEventAggregator eventAggregator,
        ISpawnsContainer spawnsContainer,
        ISpawnEditorToolService toolService,
        Models.Waypoints.IWaypointEditorService waypointService)
    {
        this.waypointService = waypointService;
        this.spawnsContainer = spawnsContainer;
        this.toolService = toolService;
        this.gameContext = gameContext;
        this.spawnSelectionService = spawnSelectionService;
        this.eventAggregator = eventAggregator;
    }

    public void Initialize()
    {
        // PublisherThread (= the MCP tool's UI thread): only enqueues, the game loop answers
        subscriptions.Add(eventAggregator.GetEvent<GameViewInfoRequestedEvent>()
            .Subscribe(r => infoRequests.Enqueue(r), ThreadOption.PublisherThread, true));
        subscriptions.Add(eventAggregator.GetEvent<CameraFlyToRequestedEvent>()
            .Subscribe(r => flyToRequests.Enqueue(r), ThreadOption.PublisherThread, true));
        subscriptions.Add(eventAggregator.GetEvent<SelectedSpawnRequestedEvent>()
            .Subscribe(r => selectionRequests.Enqueue(r), ThreadOption.PublisherThread, true));
        subscriptions.Add(eventAggregator.GetEvent<SpawnSelectRequestedEvent>()
            .Subscribe(r => selectRequests.Enqueue(r), ThreadOption.PublisherThread, true));
        subscriptions.Add(eventAggregator.GetEvent<GameViewScreenshotRequestedEvent>()
            .Subscribe(r => screenshotRequests.Enqueue(r), ThreadOption.PublisherThread, true));
    }

    public void Update(float delta)
    {
        while (infoRequests.TryDequeue(out var info))
        {
            info.Result.TrySetResult(new GameViewInfo
            {
                MapId = gameContext.CurrentMapId,
                CameraPosition = gameContext.CameraManager.Position,
                FrameTimes = ReadFrameTimes()
            });
        }

        while (flyToRequests.TryDequeue(out var fly))
        {
            var mapChanged = gameContext.CurrentMapId != fly.Map;
            if (mapChanged)
                gameContext.SetMap(fly.Map, fly.Position); // relocates with the fly-here framing once loaded
            if (fly.Position is { } position)
            {
                // also on a new map: the load only moves the camera, the direction stays
                if (fly.LookAt is { } lookAt)
                    gameContext.CameraManager.LookAt(position, lookAt);
                else if (!mapChanged)
                    gameContext.CameraManager.Relocate(position, flyHere: fly.Fly);
            }
            fly.Done.TrySetResult(mapChanged);
        }

        while (selectionRequests.TryDequeue(out var selection))
            selection.Result.TrySetResult(ExtractSelection());

        while (selectRequests.TryDequeue(out var select))
        {
            var spawn = FindLoadedSpawn(select.IsCreature, select.Guid);
            if (spawn == null)
            {
                select.Result.TrySetResult(null);
                continue;
            }
            if (select.OnlyFind)
            {
                select.Result.TrySetResult(ToInfo(spawn));
                continue;
            }
            if (select.Tool is { } tool)
                toolService.ActiveTool = tool;
            spawnSelectionService.SelectedSpawn.Value = spawn;
            if (select.EditWaypoints && spawn is CreatureSpawnInstance creature)
                waypointService.RequestEditCreaturePath(creature); // = the context menu's "Edit waypoints"
            if (select.FlyTo)
                gameContext.CameraManager.Relocate(spawn.WorldObject?.Position ?? spawn.Position, flyHere: true);
            select.Result.TrySetResult(ExtractSelection());
        }

        while (screenshotRequests.TryDequeue(out var screenshot))
        {
            try
            {
                // reads the previously completed frame
                var renderManager = (TheEngine.Managers.RenderManager)gameContext.Engine.RenderManager;
                renderManager.ScreenshotCurrentBuffer(screenshot.SceneFile);
                if (screenshot.GuiFile != null)
                    renderManager.ScreenshotGui(screenshot.GuiFile);
                var viewRect = gameContext.Engine.GameView.ViewRect;
                screenshot.SceneRectInGui = ((int)MathF.Round(viewRect.X), (int)MathF.Round(viewRect.Y),
                    (int)MathF.Round(viewRect.Width), (int)MathF.Round(viewRect.Height));
                screenshot.Done.TrySetResult(true);
            }
            catch (Exception e)
            {
                screenshot.Done.TrySetException(e);
            }
        }
    }

    private SpawnInstance? FindLoadedSpawn(bool isCreature, uint guid)
    {
        if (spawnsContainer.LoadedMap == null)
            return null;
        for (int x = 0; x < MapRenderer.StaticData.Constants.Blocks; x++)
        for (int y = 0; y < MapRenderer.StaticData.Constants.Blocks; y++)
        {
            if (spawnsContainer.SpawnsPerChunk[x, y] is not { Count: > 0 } list)
                continue;
            foreach (var spawn in list)
                if (spawn.Guid == guid && (spawn is CreatureSpawnInstance) == isCreature)
                    return spawn;
        }
        return null;
    }

    private SelectedSpawnInfo? ExtractSelection() => ToInfo(spawnSelectionService.SelectedSpawn.Value);

    private SelectedSpawnInfo? ToInfo(SpawnInstance? spawn)
    {
        return spawn switch
        {
            CreatureSpawnInstance c => new SelectedSpawnInfo
            {
                IsCreature = true,
                Guid = c.Guid,
                Entry = c.Entry,
                Name = c.CreatureTemplate.Name,
                MapId = gameContext.CurrentMapId,
                Position = c.WorldObject?.Position ?? c.Position,
                Orientation = c.Orientation,
                IsSpawnedInWorld = c.IsSpawned,
                Candidates = c.Candidates.Count > 0 ? c.Candidates : null
            },
            GameObjectSpawnInstance g => new SelectedSpawnInfo
            {
                IsCreature = false,
                Guid = g.Guid,
                Entry = g.Entry,
                Name = g.GameObjectTemplate.Name,
                MapId = gameContext.CurrentMapId,
                Position = g.WorldObject?.Position ?? g.Position,
                Orientation = g.Orientation,
                IsSpawnedInWorld = g.IsSpawned,
                Candidates = g.Candidates.Count > 0 ? g.Candidates : null
            },
            _ => null
        };
    }

    public void Dispose()
    {
        foreach (var token in subscriptions)
            token.Dispose();
        subscriptions.Clear();
        // anything still parked will never be served by this instance - cancel instead of leaking
        // the callers into their full timeout
        while (infoRequests.TryDequeue(out var info))
            info.Result.TrySetCanceled();
        while (flyToRequests.TryDequeue(out var fly))
            fly.Done.TrySetCanceled();
        while (selectionRequests.TryDequeue(out var selection))
            selection.Result.TrySetCanceled();
        while (screenshotRequests.TryDequeue(out var screenshot))
            screenshot.Done.TrySetCanceled();
    }

    private FrameTimesDto ReadFrameTimes()
    {
        ref var counters = ref gameContext.Engine.StatsManager.Counters;
        ref var stats = ref gameContext.Engine.StatsManager.RenderStats;
        var wait = counters.GpuFenceWait.Average + counters.GpuAcquire.Average + counters.GpuPresentWait.Average;
        return new FrameTimesDto
        {
            FrameMs = (float)counters.FrameTime.Average,
            UpdateMs = (float)counters.UpdateTime.Average,
            // the waits (for the last frame, for the next image, for the display) are before the part which is
            // measured as rendering, not in it: taken off it, they made it less than nothing with vsync on
            RenderMs = (float)counters.TotalRender.Average,
            WaitMs = (float)wait,
            DrawCalls = stats.InstancedDraws + stats.NonInstancedDraws,
            UpdateAllocatedBytes = (int)counters.UpdateAllocated.Average,
            RenderAllocatedBytes = (int)counters.RenderAllocated.Average,
            Textures = gameContext.Engine.StatsManager.Textures,
            TextureMegabytes = (int)(gameContext.Engine.StatsManager.TextureBytes >> 20),
            Materials = gameContext.Engine.StatsManager.Materials,
            AnimationBones = gameContext.AnimationSystem.BoneSlotsEnd,
            BufferMegabytes = (int)(gameContext.Engine.StatsManager.BufferBytes >> 20),
            ReservedGpuMegabytes = (int)(gameContext.Engine.StatsManager.ReservedGpuBytes >> 20),
            EntityMegabytes = (int)(gameContext.Engine.StatsManager.EntitiesUnmanagedBytes >> 20),
            ManagedMegabytes = (int)(GC.GetTotalMemory(false) >> 20)
        };
    }
}
