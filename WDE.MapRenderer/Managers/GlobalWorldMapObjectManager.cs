using TheEngine.ECS;
using TheEngine.Entities;
using TheMaths;
using WDE.MpqReader.Structures;

namespace WDE.MapRenderer.Managers;

/// <summary>The building which a map without terrain is made of, e.g. most of the old dungeons.</summary>
public class GlobalWorldMapObjectManager
{
    private const string Name = "Global WMO";

    private readonly IEntityManager entityManager;
    private readonly WorldManager worldManager;
    private readonly WmoManager wmoManager;
    private readonly ChunkManager chunkManager;

    private Entity entity;
    private WmoManager.WmoInstance? currentWmoInstance;
    private CancellationTokenSource? loading;

    public GlobalWorldMapObjectManager(IEntityManager entityManager,
        WorldManager worldManager,
        WmoManager wmoManager,
        ChunkManager chunkManager)
    {
        this.entityManager = entityManager;
        this.worldManager = worldManager;
        this.wmoManager = wmoManager;
        this.chunkManager = chunkManager;
    }

    public async ValueTask Load()
    {
        if (worldManager.CurrentWdt?.WorldMapObject is not { } wmo)
            return;

        var cancel = loading = new CancellationTokenSource();
        FileId wmoPath = wmo.fileId ?? worldManager.CurrentWdt?.Mwmo!;

        var wmoInstance = await wmoManager.LoadWorldMapObject(wmoPath);
        if (wmoInstance == null || cancel.IsCancellationRequested)
            return;
        currentWmoInstance = wmoInstance;

        var wmoTransform = new Transform();
        wmoTransform.Position = wmo.pos;
        wmoTransform.Rotation = Utilities.FromEuler(wmo.rot.X, wmo.rot.Y + 180, wmo.rot.Z);
        var matrix = wmoTransform.LocalToWorldMatrix;

        // the collider, the lights and the doodads are under it
        (entity, _) = chunkManager.SpawnWorldMapObject(wmoInstance, in matrix, Name, Entity.Empty);
        await chunkManager.LoadWorldMapObjectDoodads(wmoInstance, (int)wmo.doodadSet, Name, entity, matrix, cancel.Token);
    }

    public ValueTask Unload()
    {
        loading?.Cancel();
        loading = null;
        if (entity != Entity.Empty && entityManager.Exist(entity))
            entityManager.DestroyEntity(entity);
        entity = Entity.Empty;
        currentWmoInstance = null; // free the reference to the WMO instance so it can be garbage collected
        return ValueTask.CompletedTask;
    }
}
