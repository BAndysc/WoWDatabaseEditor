using System.Collections;
using TheEngine;
using TheMaths;
using WDE.MapRenderer.StaticData;
using WDE.MpqReader.DBC;
using WDE.MpqReader.Readers;
using WDE.MpqReader.Structures;

namespace WDE.MapRenderer.Managers;

public class WorldManager : System.IDisposable
{
    private readonly IGameFiles gameFiles;
    private readonly IGameContext gameContext;
    private readonly CameraManager cameraManager;
    private readonly NotificationsCenter notificationsCenter;
    private readonly ZoneAreaManager zoneAreaManager;
    private readonly AreaTableStore areaTableStore;
    private readonly Engine engine;
    private readonly IGameProperties gameProperties;
    private AdtChunkType[,] presentChunks = new AdtChunkType[64, 64];
    private Vector3? teleportPosition;
    // the placements of the camera when the map which loads now became the map of the view
    private int placementsWhenMapWasSet;
    private int teleportMapId = -1;
    
    public WorldManager(IGameFiles gameFiles,
        IGameContext gameContext,
        CameraManager cameraManager,
        NotificationsCenter notificationsCenter,
        ZoneAreaManager zoneAreaManager,
        AreaTableStore areaTableStore,
        Engine engine,
        IGameProperties gameProperties)
    {
        this.gameFiles = gameFiles;
        this.gameContext = gameContext;
        this.cameraManager = cameraManager;
        this.notificationsCenter = notificationsCenter;
        this.zoneAreaManager = zoneAreaManager;
        this.areaTableStore = areaTableStore;
        this.engine = engine;
        this.gameProperties = gameProperties;
    }
    
    public WDT? CurrentWdt { get; private set; }
    public WDL? CurrentWdl { get; private set; }

    private int? prevAreaId;
    public unsafe void Update(float delta)
    {
        if (!gameProperties.LoadWorld)
        {
            return;
        }
        var areaId = zoneAreaManager.GetAreaId(gameContext.CurrentMapId, cameraManager.Position);
        if (areaId != prevAreaId)
        {
            prevAreaId = areaId;
            if (areaId.HasValue)
            {
                if (areaTableStore.TryGetValue((uint)areaId.Value, out var zone))
                {
                    notificationsCenter.ShowMessage(zone->Name);
                }
            }
        }
    }

    public async ValueTask LoadOptionals(CancellationToken cancel)
    {
    }
    
    public async ValueTask LoadMap(CancellationToken cancel)
    {
        // the default placement below runs when loading ends; a camera moved meanwhile (camera_fly_to right after the
        // view opened, the user flying around) was thrown back to the default position
        var cameraAtLoadStart = cameraManager.Position;
        var loadingMapId = gameContext.CurrentMapId;
        string wdtPath, wdlPath;
        unsafe
        {
            if (gameContext.CurrentMap == null)
                throw new Exception();
            wdtPath = gameFiles.Wdt(gameContext.CurrentMap->Directory);
            wdlPath = gameFiles.Wdl(gameContext.CurrentMap->Directory);
        }
        // both are only read here: the arrays go back to the pool whichever way this ends
        using var wdtBytes = await gameFiles.ReadFile(wdtPath);
        using var wdlBytes = await gameFiles.ReadFile(wdlPath);
        if (wdtBytes == null)
        {
            ClearData();
            Console.WriteLine("Couldn't load map " + wdtPath + ". This is quite fatal...");
            return;
        }
        
        ClearData();

        WDL? wdl = null;
        await engine.EnterThreadPool;
        var wdt = new WDT(new MemoryBinaryReader(wdtBytes), gameFiles.WoWVersion);
        if (wdlBytes != null)
        {
            wdl = new WDL(new MemoryBinaryReader(wdlBytes));
        }

        await engine.EnterGameLoop;
        // a map switch during this load (camera_fly_to to another map right after the view opened, before its first
        // map finished) made this load stale: it used up the position meant for the next map, whose own load then
        // put the camera at the default place - and its data must not replace the new map's. A cancelled load (the map
        // reloaded right away) is replaced the same way.
        if (gameContext.CurrentMapId != loadingMapId || cancel.IsCancellationRequested)
            return;
        CurrentWdt = wdt;
        CurrentWdl = wdl;

        Vector3 middlePosSum = Vector3.Zero;
        int chunks = 0;
        foreach (var chunk in CurrentWdt.Chunks)
        {
            presentChunks[chunk.Y, chunk.X] = chunk.HasAdt ? (chunk.IsAllWater ? AdtChunkType.AllWater : AdtChunkType.Regular) : AdtChunkType.None;
            if (chunk.HasAdt)
            {
                middlePosSum += chunk.MiddlePosition;
                chunks++;
            }
        }
        
        if (teleportPosition.HasValue && teleportMapId == loadingMapId)
        {
            cameraManager.Relocate(teleportPosition.Value);
            teleportPosition = null;
        }
        else if (Vector3.Distance(cameraManager.Position, cameraAtLoadStart) > 0.01f ||
                 cameraManager.Placements != placementsWhenMapWasSet)
        {
            // moved during loading, or put somewhere since this map was chosen (also before the loading began: a
            // request which came with the opening of the view) - keep it
        }
        else if (chunks > 0)
        {
            var avg = middlePosSum / chunks;
            if (gameContext.CurrentMapId == 1)
            {
                // this is just for debugging
                // since the beginning this was the initial position in Kalimdor
                // and it is quite nice starting position
                cameraManager.Relocate(new Vector3(285.396f, -4746.17f, 9.48428f + 20));
            }
            else
                cameraManager.Relocate(avg.WithZ(100));
        }
        else
        {
            if (CurrentWdt.WorldMapObject != null)
            {
                cameraManager.Relocate(CurrentWdt.WorldMapObject.Value.pos.WithZ(100));
            }
        }
    }

    /// <summary>Forgets the tiles of the map which was open: until the next one is read, no tile is there.
    /// Without it the tiles of the old map were asked for in the folder of the new one.</summary>
    public void ClearData()
    {
        CurrentWdt = null;
        CurrentWdl = null;
        for (int y = 0; y < 64; ++y)
        {
            for (int x = 0; x < 64; ++x)
            {
                presentChunks[y, x] = AdtChunkType.None;
            }
        }
    }

    public void Dispose()
    {
    }

    public bool IsChunkPresent(int chunkX, int chunkY, out AdtChunkType type)
    {
        type = default;
        if (chunkX < 0 || chunkX >= 64 || chunkY < 0 || chunkY >= 64 || presentChunks[chunkY, chunkX] == AdtChunkType.None)
            return false;
        type = presentChunks[chunkY, chunkX];
        return true;
    }

    public void SetNextTeleportPosition(Vector3? teleportPosition)
    {
        this.teleportPosition = teleportPosition;
        teleportMapId = gameContext.CurrentMapId; // SetMap sets the new map first
        placementsWhenMapWasSet = cameraManager.Placements;
    }
}