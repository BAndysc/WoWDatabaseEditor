using WDE.Common.Utils;
using Hexa.NET.ImGui;
using System.Collections;
using TheEngine;
using TheEngine.Interfaces;
using TheEngine.Utils;
using TheEngine.Utils.ImGuiHelper;
using TheMaths;

namespace WDE.MapRenderer.Managers;

public class LoadingToken
{
    private CancellationTokenSource? cancellationSource = new();

    public bool Loaded => cancellationSource == null;
    
    public CancellationToken CancellationToken => cancellationSource?.Token ?? CancellationToken.None;

    public void MarkAsLoaded()
    {
        cancellationSource = null;
    }
    
    public bool IsCancellationRequested()
    {
        return cancellationSource?.IsCancellationRequested ?? false;
    }
    
    public void Cancel()
    {
        cancellationSource?.Cancel();
    }
}

public class LoadingManager : IDisposable
{
    private readonly IGameContext gameContext;
    private readonly IUIManager uiManager;
    private readonly ChunkManager chunkManager;
    private readonly GlobalWorldMapObjectManager globalWorldMapObjectManager;
    private readonly LowDetailHeightMapManager lowDetailHeightMapManager;
    private readonly ZoneAreaManager zoneAreaManager;
    private readonly WorldManager worldManager;
    private readonly Engine engine;
    private readonly IGameProperties gameProperties;
    private int? currentLoadedMap;
    private LoadingToken? loadingToken;
    private SimpleBox loadingNotificationBox;
    
    public bool EssentialLoadingInProgress { get; private set; }
    
    public LoadingManager(IGameContext gameContext,
        IUIManager uiManager,
        ChunkManager chunkManager, 
        GlobalWorldMapObjectManager globalWorldMapObjectManager,
        LowDetailHeightMapManager lowDetailHeightMapManager,
        ZoneAreaManager zoneAreaManager,
        WorldManager worldManager,
        Engine engine,
        IGameProperties gameProperties)
    {
        this.gameContext = gameContext;
        this.uiManager = uiManager;
        this.chunkManager = chunkManager;
        this.globalWorldMapObjectManager = globalWorldMapObjectManager;
        this.lowDetailHeightMapManager = lowDetailHeightMapManager;
        this.zoneAreaManager = zoneAreaManager;
        this.worldManager = worldManager;
        this.engine = engine;
        this.gameProperties = gameProperties;

        this.loadingNotificationBox = new SimpleBox(engine, BoxPlacement.BottomCenter);
    }

    public unsafe void Update(float delta)
    {
        if (!gameProperties.LoadWorld)
        {
            return;
        }
        if (gameContext.CurrentMap != null && currentLoadedMap != gameContext.CurrentMap->Id)
        {
            bool isFirst = currentLoadedMap == null;
            currentLoadedMap = gameContext.CurrentMap->Id;
            var oldLoadingToken = loadingToken;
            loadingToken = new LoadingToken();
            LoadingCoroutine(currentLoadedMap.Value, isFirst, oldLoadingToken, loadingToken).FireAndForget();
        }
    }

    private async ValueTask LoadingCoroutine(int map, bool isFirst, LoadingToken? old, LoadingToken newToken)
    {
        EssentialLoadingInProgress = true;
        worldManager.ClearData();
        try
        {
            if (old != null)
            {
                old.Cancel();
                while (!old.Loaded)
                    await engine.NextFrame; // wait for previous loading to finish
            }

            // the teardown steps are independent: one failing must not leave the old map half there and the new
            // one never loaded
            await Try("unloading world map objects", () => globalWorldMapObjectManager.Unload());
            await Try("unloading chunks", () => chunkManager.UnloadAllChunks());
            lowDetailHeightMapManager.Unload();
            if (!isFirst)
                HeapCompaction.CompactIfWorthIt(); // the view shows that it loads anyway

            await zoneAreaManager.Load();

            await worldManager.LoadMap(newToken.CancellationToken);

            if (loadingToken == newToken)
                EssentialLoadingInProgress = false;

            lowDetailHeightMapManager.Load();

            await globalWorldMapObjectManager.Load();

            await worldManager.LoadOptionals(newToken.CancellationToken);
        }
        catch (OperationCanceledException)
        {
            // a newer map change cancelled this one
        }
        catch (Exception e)
        {
            Console.WriteLine($"Exception while loading map {map}");
            Console.WriteLine(e);
        }
        finally
        {
            // always released: the next map change waits for this token, and a throw used to leave it pending
            // forever - the view stayed on "Loading essential things" and no other map could load
            newToken.MarkAsLoaded();
            if (loadingToken == newToken)
            {
                EssentialLoadingInProgress = false;
                loadingToken = null;
            }
        }
    }

    private static async ValueTask Try(string what, Func<ValueTask> step)
    {
        try
        {
            await step();
        }
        catch (Exception e)
        {
            Console.WriteLine("Exception while " + what);
            Console.WriteLine(e);
        }
    }

    public void Dispose()
    {
    }

    /// <summary>Screen rect of the loading box drawn last frame, empty while nothing loads - bottom-center overlays
    /// (the spawn editor's hint bar) lift themselves above it.</summary>
    public static RectangleF LastLoadingBoxRect { get; private set; }

    public void RenderGUI()
    {
        if (loadingToken != null)
        {
            string message = EssentialLoadingInProgress ? "Loading essential things" : "Loading less important things";
            loadingNotificationBox.Draw(message);
            LastLoadingBoxRect = loadingNotificationBox.LastDrawnRect;
        }
        else
            LastLoadingBoxRect = default;
    }
}