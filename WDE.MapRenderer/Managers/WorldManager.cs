using System.Collections;
using TheEngine;
using TheEngine.Utils;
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
        // the maps laid over the one which was open are not laid over the next one
        TerrainSwapsForgotten++;
        terrainSwaps.Clear();
        terrainSwapsAsked++;
        Array.Clear(swappedTiles);
        TerrainSwapsVersion++;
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
        if (chunkX < 0 || chunkX >= 64 || chunkY < 0 || chunkY >= 64)
            return false;
        type = presentChunks[chunkY, chunkX];
        // a tile can be only in a map which is laid over this one
        if (type == AdtChunkType.None && swappedTiles[chunkY, chunkX] != null)
            type = AdtChunkType.Regular;
        return type != AdtChunkType.None;
    }

    // Maps which are laid over the open one ("terrain swaps": the same place in another state of the world).
    // A tile which such a map has is shown in place of the tile of the open map.
    private readonly List<uint> terrainSwaps = new();
    private string?[,] swappedTiles = new string?[64, 64];
    private WdtFlags[,] swappedTileFlags = new WdtFlags[64, 64];
    private int terrainSwapsAsked;

    /// <summary>Goes up when the tiles of the laid over maps change: who shows tiles looks again at where they come from</summary>
    public int TerrainSwapsVersion { get; private set; }

    public IReadOnlyList<uint> TerrainSwaps => terrainSwaps;

    /// <summary>Goes up when a load of a map took the laid over maps away: who had asked for them asks again
    /// (and doesn't when it was the user who took them away)</summary>
    public int TerrainSwapsForgotten { get; private set; }

    /// <summary>The folder of the map whose tile is shown here in place of the one of the open map, null = none</summary>
    public string? GetSwappedTileDirectory(int chunkX, int chunkY)
    {
        return chunkX < 0 || chunkX >= 64 || chunkY < 0 || chunkY >= 64 ? null : swappedTiles[chunkY, chunkX];
    }

    /// <summary>How the tile here is written: as its own map says when it comes from a laid over map</summary>
    public WdtFlags? GetTileFlags(int chunkX, int chunkY)
    {
        return GetSwappedTileDirectory(chunkX, chunkY) != null ? swappedTileFlags[chunkY, chunkX] : CurrentWdt?.Header.flags;
    }

    /// <summary>Lays these maps over the open one (none = only the open one). Cheap when nothing changes.</summary>
    public void SetTerrainSwaps(IReadOnlyList<uint>? maps)
    {
        int count = maps?.Count ?? 0;
        bool same = count == terrainSwaps.Count;
        for (int i = 0; same && i < count; ++i)
            same = maps![i] == terrainSwaps[i];
        if (same)
            return;
        terrainSwaps.Clear();
        for (int i = 0; i < count; ++i)
            terrainSwaps.Add(maps![i]);
        LoadTerrainSwaps(++terrainSwapsAsked, gameContext.CurrentMapId).FireAndForget();
    }

    private async ValueTask LoadTerrainSwaps(int asked, int mapId)
    {
        var tiles = new string?[64, 64];
        var flags = new WdtFlags[64, 64];
        // a later map of the list lies over an earlier one
        for (int i = 0; i < terrainSwaps.Count && asked == terrainSwapsAsked; ++i)
        {
            string directory;
            unsafe
            {
                // only a map which is made to lie over this one
                if (!gameContext.DbcManager.MapStore.TryGetValue((int)terrainSwaps[i], out var map) || map->ParentMapId != mapId)
                    continue;
                directory = map->Directory.ToString();
            }
            using var bytes = await gameFiles.ReadFile(gameFiles.Wdt(directory), true);
            if (bytes == null || asked != terrainSwapsAsked)
                continue;
            WDT wdt;
            try
            {
                wdt = new WDT(new MemoryBinaryReader(bytes), gameFiles.WoWVersion);
            }
            catch (Exception e)
            {
                Console.WriteLine("Couldn't read the map " + directory + " which is laid over this one: " + e.Message);
                continue;
            }
            foreach (var chunk in wdt.Chunks)
            {
                if (chunk.HasAdt)
                {
                    tiles[chunk.Y, chunk.X] = directory;
                    flags[chunk.Y, chunk.X] = wdt.Header.flags;
                }
            }
        }
        if (asked != terrainSwapsAsked || mapId != gameContext.CurrentMapId)
            return;
        swappedTiles = tiles;
        swappedTileFlags = flags;
        TerrainSwapsVersion++;
    }

    public void SetNextTeleportPosition(Vector3? teleportPosition)
    {
        this.teleportPosition = teleportPosition;
        teleportMapId = gameContext.CurrentMapId; // SetMap sets the new map first
        placementsWhenMapWasSet = cameraManager.Placements;
    }
}