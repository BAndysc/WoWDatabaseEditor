using TheEngine.Utils;
using System.Diagnostics;
using TheEngine.Resources;
using TheEngine.Components;
using TheEngine.ECS;
using TheEngine.Entities;
using TheEngine.Interfaces;
using TheEngine.Managers;
using TheEngine.Structures;
using TheMaths;

namespace TheEngine.Rendering;

/// <summary>
/// The built-in stage that draws all ECS mesh-renderer entities: culls and sorts them
/// in <see cref="PrepareFrame"/>, then records the opaque and transparent ranges at the
/// respective render points, batching consecutive identical draws into instanced draws.
/// Also keeps the draw-index-to-entity mapping that object picking reads back.
///
/// The collected/sorted draw list lives in a <see cref="RenderSet"/>. Normally only
/// <see cref="mainSet"/> (culled against the game camera) is built and BOTH views draw it -
/// so the scene view shows exactly what the game view renders. When the scene view opts into
/// its own culling (<see cref="EngineSceneView.OwnCulling"/>), a second <see cref="sceneSet"/>
/// is built against the scene-view camera and the scene view draws that instead.
/// </summary>
internal sealed partial class ObjectDrawRenderStage : IRenderStage
{
    // Everything that describes one camera's collected, sorted, instanced draw list. We keep two:
    // mainSet (game camera) and sceneSet (scene-view camera, only when it culls independently).
    private sealed class RenderSet
    {
        // the collected renderers (copies, carrying their ResidentSlot), sorted for batching
        public MeshRenderer[] renderers = new MeshRenderer[10000];
        public int opaque;
        public int transparent;
        public int totalToDraw;

        // slots[i] = the resident slot of renderers[i]: the only per-frame instancing upload. Each
        // instanced batch offsets into it via firstInstance (gl_InstanceIndex = firstInstance + i) and
        // the shaders read the resident arrays at instanceSlots[gl_InstanceIndex], so set 1 stays
        // identical across consecutive same-material batches and the descriptor write is cached.
        public uint[] slots = new uint[1];
        public bool slotsReady;
        public bool slotsUploaded;
        public INativeBuffer? slotsBuffer;
    }

    private readonly ResidentInstances resident;
    private GpuDrivenScene? gpuScene;
    private readonly global::TheEngine.Vulkan.VulkanRenderBackend vulkanBackend;
    private bool gpuDispatched;

    /// <summary>True when the game camera and the shadow cascades are culled and drawn on the GPU
    /// (<see cref="DispatchGpuCulling"/> must then run each frame before the draws).</summary>
    internal bool GpuDriven => gpuScene != null;

    private readonly Engine engine;
    private readonly RenderManager renderManager;

    private readonly Archetype updateWorldBoundsArchetype;
    private readonly Archetype toCullArchetype;
    private readonly Archetype toRenderArchetype;
    private readonly Archetype entitiesSharingRenderingArchetype;
    private readonly Archetype dynamicParentedRenderersArchetype;
    private readonly Archetype dirtMeshRenderersArchetype;

    private readonly Stopwatch boundsUpdate = new();
    private readonly Stopwatch culler = new();
    private readonly Stopwatch sorting = new();
    private readonly Stopwatch drawing = new();

    private readonly RenderSet mainSet = new();
    private readonly RenderSet sceneSet = new();
    // true for the rest of the frame once PrepareSceneFrame built sceneSet; reset by PrepareFrame.
    private bool sceneSetActive;

    // Shadow casters: a SEPARATE opaque set collected without ANY camera cull (all non-force-disabled
    // opaque renderers whose bounds reach into the shadow distance of the camera), so objects
    // behind/beside the camera - or distance-culled for the view - still cast shadows into the view.
    // The jobs deliberately ignore RenderEnabledBit's culled bit (written by CollectInto for the
    // camera) and test only explicit hiding. Built in PrepareFrame alongside the camera set, with
    // its own sort + instancing buffers, and drawn on RenderPoint.Shadow.
    private MeshRenderer[] shadowCasters = new MeshRenderer[1];
    private int shadowCasterCount;
    private uint[] shadowSlots = new uint[1];
    private float shadowCasterReach;
    private bool shadowBuffersReady;
    private bool shadowBuffersUploaded;
    private INativeBuffer? shadowSlotsBuffer;

    public string Name => "Objects";

    public RenderPoint RenderPoints => RenderPoint.Opaque | RenderPoint.Transparent | RenderPoint.DepthPrepass | RenderPoint.Shadow;

    internal ObjectDrawRenderStage(Engine engine, RenderManager renderManager)
    {
        this.engine = engine;
        this.renderManager = renderManager;
        vulkanBackend = (global::TheEngine.Vulkan.VulkanRenderBackend)engine.Backend;
        resident = new ResidentInstances(engine, vulkanBackend);
        ApplyCullingMode();

        entitiesSharingRenderingArchetype = engine.entityManager.NewArchetype()
            .WithComponentData<ShareRenderEnabledBit>()
            .WithComponentData<RenderEnabledBit>();

        dynamicParentedRenderersArchetype = engine.entityManager.NewArchetype()
            .WithComponentData<CopyParentTransform>()
            .WithComponentData<DirtyPosition>()
            .WithComponentData<LocalToWorld>()
            .WithComponentData<RenderEnabledBit>();

        updateWorldBoundsArchetype = engine.entityManager.NewArchetype()
            .WithComponentData<LocalToWorld>()
            .WithComponentData<WorldMeshBounds>()
            .WithComponentData<DirtyPosition>()
            .WithComponentData<MeshBounds>();

        toCullArchetype = engine.entityManager.NewArchetype()
            .WithComponentData<RenderEnabledBit>()
            .WithComponentData<LocalToWorld>()
            .WithComponentData<PerformCullingBit>()
            .WithComponentData<WorldMeshBounds>();

        toRenderArchetype = engine.entityManager.NewArchetype()
            .WithComponentData<RenderEnabledBit>()
            .WithComponentData<LocalToWorld>()
            .WithComponentData<WorldMeshBounds>()
            .WithComponentData<MeshRenderer>();

        dirtMeshRenderersArchetype = engine.entityManager.NewArchetype()
            .WithComponentData<DirtyPosition>()
            .WithComponentData<MeshRenderer>()
            .WithComponentData<LocalToWorld>();
    }

    /// <summary>Max distance from the camera to the farthest bounds point of any collected shadow
    /// caster this frame; the cascade fit uses it to pull the light near plane back far enough that
    /// no collected caster is ever clipped (see CascadedShadowMapManager.ComputeCascades).</summary>
    internal float ShadowCasterReach => shadowCasterReach;

    // The shadow camera is pulled back to have every caster before it. What is further from the camera than the
    // shadows go and this much more casts no shadow which can be seen, so it doesn't have to be covered - and one
    // object with bounds which are not true (infinite, or of the size of a continent) can't stretch the shadow
    // camera so far that no shadow is left of anything.
    private const float MaxCasterReachBeyond = 2000;
    // bounds which reach this far are not of anything real: they are said in the log, once for an object
    private const float BrokenCasterReach = 100000;
    private Entity saidBrokenCaster;

    internal static float LimitCasterReach(float reach, float shadowDistance)
    {
        float limit = shadowDistance + MaxCasterReachBeyond;
        // not a number is not below the limit either
        return reach < limit ? reach : limit;
    }

    // The picking attachment holds the drawn instance's resident slot + 1 (ResidentInstances), so both
    // views resolve a pick through the slot owners, whichever set produced the image.

    /// <summary>Picking results below this (slot + 1 &lt;= it) can be resolved.</summary>
    internal int TotalToDraw => resident.SlotCount;

    /// <summary>Maps a picked index (the instance's resident slot) back to its entity.</summary>
    internal Entity EntityAtIndex(uint index) => resident.OwnerOf((int)index);

    internal int SceneViewTotalToDraw => resident.SlotCount;

    internal Entity SceneViewEntityAtIndex(uint index) => resident.OwnerOf((int)index);

    /// <summary>GPU mode: adds what the GPU drew (as of the last stats readback, a few frames old) to the
    /// frame's counters, which otherwise only see the CPU-issued draws.</summary>
    internal void AddGpuStats(ref RenderStats stats)
    {
        if (gpuScene == null)
            return;
        stats.InstancedDraws += gpuScene.StatsBatches;
        stats.InstancedDrawSaved += gpuScene.StatsInstancingSaved;
        stats.IndicesDrawn += (int)Math.Min(int.MaxValue, gpuScene.StatsIndices);
        stats.TrianglesDrawn += (int)Math.Min(int.MaxValue, gpuScene.StatsIndices / 3);
    }

    internal bool GpuCullingAvailable => GpuDrivenScene.IsSupported(vulkanBackend);
    internal bool GpuCullingRecommended => GpuDrivenScene.IsRecommended(vulkanBackend);

    // GPU-driven culling + indirect draws for the game camera and the shadow cascades, or the CPU-culled
    // path, per Engine.ObjectCulling. A new GpuDrivenScene starts empty and fills itself on the next sync
    // (it rebuilds its slots from the live renderers and drops the unseen ones every frame), so switching
    // at a frame boundary needs nothing else; the old scene's buffers are destroyed once frames in flight finish.
    private void ApplyCullingMode()
    {
        bool wantGpu = engine.ObjectCulling switch
        {
            ObjectCullingMode.Gpu => GpuCullingAvailable,
            ObjectCullingMode.Cpu => false,
            _ => GpuCullingRecommended,
        };
        if (wantGpu == (gpuScene != null))
            return;
        if (wantGpu)
            gpuScene = new GpuDrivenScene(engine, vulkanBackend, resident);
        else
        {
            gpuScene!.Dispose();
            gpuScene = null;
        }
    }

    public void PrepareFrame(ICamera camera)
    {
        ApplyCullingMode();
        // game camera owns IsCulled / WorldMeshBounds this frame; a later PrepareSceneFrame may
        // overwrite IsCulled for the scene camera, which is fine since mainSet is already collected.
        sceneSetActive = false;
        resident.BeginFrame();

        var cameraPosition = camera.Transform.Position;

        boundsUpdate.Restart();
        updateWorldBoundsArchetype.ParallelForEach<LocalToWorld, MeshBounds, WorldMeshBounds, DirtyPosition>((itr, thread, start, end, l2w, meshBounds, worldMeshBounds, dirtyBit) =>
        {
            Span<Vector3> corners = stackalloc Vector3[8];
            for (int i = start; i < end; ++i)
            {
                if (!dirtyBit[i])
                    continue;

                worldMeshBounds[i] = RenderManager.LocalToWorld(in meshBounds[i], in l2w[i], ref corners);
            }
        });
        boundsUpdate.Stop();
        engine.statsManager.Counters.BoundsCalc.Add(boundsUpdate.Elapsed.TotalMilliseconds);

        if (gpuScene != null)
        {
            gpuDispatched = false;
            CullEntities(camera);
            SyncGpuScene(cameraPosition);
            resident.Flush();
            gpuScene.Flush();
            return;
        }

        CollectInto(camera, mainSet);
        CollectShadowCasters(renderManager.LayersArray, cameraPosition);
        resident.Flush();
    }

    // GPU mode: one pass over every renderer that records its eligibility (from the entity cull bits,
    // layers and Hidden), transform, material and box into the GPU scene; only changes get uploaded.
    // Also measures the shadow casters' reach (the cascades' light volumes must enclose them).
    // The common case (slot, group and material unchanged: just compare) runs on the worker threads in
    // pieces of SyncPieceSize entities; renderers that need a slot or group assigned are done by a
    // sequential pass afterwards, which only runs on frames that have any.
    private const int SyncPieceSize = 256;
    private float syncShadowDistance;
    private Vector3 syncCameraPosition;
    private readonly List<(IChunkDataIterator chunk, int start, int end)> syncPieces = new();
    private GpuDrivenScene.SyncThread[] syncThreads = Array.Empty<GpuDrivenScene.SyncThread>();
    private int syncNextPiece;

    private bool syncRefreshBounds;
    private int syncGeometryVersion = -1;

    private void SyncGpuScene(Vector3 cameraPosition)
    {
        // renderer bounds are computed when first needed, but a mesh may get its geometry (and bounds)
        // only later (async loading, edits): when any mesh changed since the last sync, recompute them all
        int geometryVersion = Volatile.Read(ref global::TheEngine.Vulkan.MeshGeometry.Version);
        syncRefreshBounds = geometryVersion != syncGeometryVersion;
        syncGeometryVersion = geometryVersion;
        syncShadowDistance = renderManager.ShadowDistance;
        syncCameraPosition = cameraPosition;
        var gpu = gpuScene!;
        gpu.BeginSync();

        syncPieces.Clear();
        var iterator = engine.entityManager.ArchetypeIterator(toRenderArchetype);
        while (iterator.MoveNext())
        {
            var chunk = iterator.Current;
            for (int start = 0; start < chunk.Length; start += SyncPieceSize)
                syncPieces.Add((chunk, start, Math.Min(chunk.Length, start + SyncPieceSize)));
        }

        int threads = Environment.ProcessorCount; // NaiveThreadPool runs exactly one slice per core
        if (syncThreads.Length != threads)
        {
            syncThreads = new GpuDrivenScene.SyncThread[threads];
            for (int i = 0; i < threads; ++i)
                syncThreads[i] = new GpuDrivenScene.SyncThread();
        }
        foreach (var t in syncThreads)
        {
            t.Slow = 0;
            t.ShadowReach = 0;
            t.BrokenCaster = Entity.Empty;
        }
        syncNextPiece = -1;
        if (syncPieces.Count > 1)
            global::TheEngine.Utils.NaiveThreadPool.Pool.InvokeParallel(SyncWorker, threads);
        else
            SyncWorker(0);

        float reach = 0;
        int slow = 0;
        foreach (var t in syncThreads)
        {
            reach = MathF.Max(reach, t.ShadowReach);
            slow += t.Slow;
            if (t.BrokenCaster != Entity.Empty && t.BrokenCaster != saidBrokenCaster)
            {
                saidBrokenCaster = t.BrokenCaster;
                var name = engine.entityManager.HasComponent<EntityName>(t.BrokenCaster)
                    ? System.Text.Encoding.UTF8.GetString(engine.entityManager.GetComponent<EntityName>(t.BrokenCaster).AsSpan()).TrimEnd('\0') : "";
                Console.WriteLine($"[shadows] the bounds of {t.BrokenCaster} '{name}' are broken: the shadow camera is not stretched to have all of it");
            }
            gpu.MergeThread(t);
        }

        if (slow > 0)
        {
            foreach (var (chunk, start, end) in syncPieces)
                SyncPiece(chunk, start, end, null);
        }

        gpu.EndSync();
        shadowCasterReach = reach;
    }

    private void SyncWorker(int thread)
    {
        var state = syncThreads[thread];
        while (true)
        {
            int piece = Interlocked.Increment(ref syncNextPiece);
            if (piece >= syncPieces.Count)
                return;
            var (chunk, start, end) = syncPieces[piece];
            SyncPiece(chunk, start, end, state);
        }
    }

    // thread != null: the parallel fast pass (counts what it can't do in thread.Slow);
    // thread == null: the sequential pass that does the rest
    private void SyncPiece(IChunkDataIterator chunk, int start, int end, GpuDrivenScene.SyncThread? thread)
    {
        var meshRenderers = chunk.ArrayDataAccess<MeshRenderer>();
        var renderBits = chunk.DataAccess<RenderEnabledBit>();
        var l2w = chunk.DataAccess<LocalToWorld>();
        var entityBounds = chunk.DataAccess<WorldMeshBounds>();
        var layers = renderManager.LayersArray;
        var gpu = gpuScene!;
        var meshManager = engine.meshManager;
        float shadowDist = syncShadowDistance;
        var cameraPosition = syncCameraPosition;
        float reach = 0;
        int slow = 0;
        for (int i = start; i < end; ++i)
        {
            var bit = renderBits[i];
            bool layerEnabled = !(bit.Layer > 0 && layers[bit.Layer].IsDisabled);
            bool cameraEligible = layerEnabled && bit;
            bool shadowEligible = layerEnabled && !bit.IsForceDisabled();
            ref var localToWorld = ref l2w[i];
            var entity = chunk[i];
            var span = meshRenderers[i];
            for (int j = 0; j < span.Length; ++j)
            {
                ref var renderer = ref span[j];
                if (thread == null && gpu.SyncedThisFrame(in renderer, entity, j))
                    continue;
                if (syncRefreshBounds || renderer.WorldBounds.box == default)
                {
                    var mesh = meshManager.GetMeshByHandle(renderer.MeshHandle);
                    renderer.WorldBounds = RenderManager.LocalToWorld(new MeshBounds() { box = mesh.Bounds }, in localToWorld);
                }
                // the GPU tests every renderer's own box, while the CPU path culls a single-renderer entity by
                // the entity's WorldMeshBounds only - and those may be larger than the mesh's: terrain shares one
                // flat (z = 0) tile mesh whose heights the vertex shader applies, so only the entity bounds hold
                // the tile's height range (the flat box alone culled on-screen tiles of high terrain, whose z = 0
                // box lies below the view). The union is never smaller than either.
                var box = renderer.WorldBounds.box;
                if (span.Length == 1 && entityBounds[i].box != default)
                    box = BoundingBox.Merge(box, entityBounds[i].box);
                uint flags = 0;
                if (!renderer.Hidden)
                {
                    if (cameraEligible)
                        flags |= GpuDrivenScene.FlagCamera;
                    if (shadowEligible && renderer.Opaque && !renderer.DontCastShadows)
                    {
                        flags |= GpuDrivenScene.FlagShadow;
                        if (thread != null)
                        {
                            var center = (box.Minimum + box.Maximum) * 0.5f;
                            float radius = (box.Maximum - box.Minimum).Length() * 0.5f;
                            float dist = (center - cameraPosition).Length();
                            if (dist - radius <= shadowDist)
                            {
                                reach = MathF.Max(reach, LimitCasterReach(dist + radius, shadowDist));
                                if (!(dist + radius < BrokenCasterReach))
                                    thread.BrokenCaster = entity;
                            }
                        }
                    }
                }
                if (thread != null)
                {
                    if (!gpu.TrySyncFast(ref renderer, entity, j, in localToWorld, in box, flags, thread))
                        slow++;
                }
                else
                    gpu.Sync(ref renderer, entity, j, in localToWorld, in box, engine.materialManager.GetMaterialByHandle(renderer.MaterialHandle), flags);
            }
        }
        if (thread != null)
        {
            thread.ShadowReach = MathF.Max(thread.ShadowReach, reach);
            thread.Slow += slow;
        }
    }

    /// <summary>GPU mode: culls the camera and the shadow cascades (their light view-projections, or
    /// none when shadows are off) on the GPU. Outside a rendering pass, once per frame before drawing.</summary>
    internal void DispatchGpuCulling(EngineCommandList cl, ICamera camera, ReadOnlySpan<Matrix> cascadeViewProjections)
    {
        if (gpuScene == null)
            return;
        gpuScene.Dispatch(cl, camera.ViewMatrix * camera.ProjectionMatrix, camera.Transform.Position, cascadeViewProjections, renderManager.ShadowDistance, camera.ViewDistanceModifier, renderManager.ShadowCascadeMinRadius);
        gpuDispatched = true;
    }

    /// <summary>
    /// Builds <see cref="sceneSet"/> by culling/collecting against the scene-view camera, so the scene
    /// view can render what ITS camera sees rather than the game camera's set. Must run after
    /// <see cref="PrepareFrame"/> (which refreshes WorldMeshBounds and collects the shadow casters):
    /// this only re-runs the per-camera cull + collect, reusing the bounds computed there.
    /// </summary>
    public void PrepareSceneFrame(ICamera camera)
    {
        CollectInto(camera, sceneSet);
        resident.Flush();
        sceneSetActive = true;
    }

    // Culls every renderer against `camera`, then collects + sorts the survivors and builds the
    // per-frame instancing buffers into `set`. Assumes WorldMeshBounds are already current for the
    // frame (PrepareFrame updates them). Writes RenderEnabledBit.IsCulled for `camera`.
    private ICamera _cachedCamera;
    private BoundingFrustum _cachedFrustum;
    private RenderSet _cachedRenderSet;
    private int opaqueIndex = 0;
    private int transparentIndex = 0;
    private (int opaque, int transparent)[] count = new (int, int)[EntityExtensions.ParallelThreads];
    private void CollectInto(ICamera camera, RenderSet set)
    {
        _cachedRenderSet = set;
        CullEntities(camera);
        CollectCulled(set);
    }

    // Entity-level culling for `camera` (distance + frustum against the entity's WorldMeshBounds,
    // parent / shared render bits), written to RenderEnabledBit.IsCulled - also read by other
    // systems (e.g. animation skips culled models). Then refreshes the dirty renderers' WorldBounds.
    private void CullEntities(ICamera camera)
    {
        _cachedCamera = camera;
        _cachedFrustum = new BoundingFrustum(camera.ViewMatrix * camera.ProjectionMatrix);

        culler.Restart();
        toCullArchetype.ParallelForEachState<ObjectDrawRenderStage, LocalToWorld, PerformCullingBit, RenderEnabledBit, WorldMeshBounds>(this, static
            (that, itr, thread, start, end, l2w, _ , bits, worldMeshBounds) =>
        {
            var cameraPosition = that._cachedCamera.Transform.Position;
            var layers = that.renderManager.LayersArray;
            float mod = that._cachedCamera.ViewDistanceModifier * that._cachedCamera.ViewDistanceModifier;

            for (int i = start; i < end; ++i)
            {
                if (bits[i].IsForceDisabled())
                    continue;

                if (bits[i].Layer > 0 && layers[bits[i].Layer].IsDisabled)
                    continue;

                ref var boundingBox = ref worldMeshBounds[i].box;
                var pos = boundingBox.Center;
                var boundingBoxSize = boundingBox.Size;
                var size = boundingBoxSize.X + boundingBoxSize.Y + boundingBoxSize.Z;
                size = MathF.Sqrt(Math.Max(size, 10));
                bool doRender = (pos - cameraPosition).LengthSquared() < (size) * (size) * (size) * mod;
                if (doRender)
                {
                    bits[i].IsCulled = that._cachedFrustum.Contains(ref boundingBox) == ContainmentType.Disjoint;
                }
                else
                    bits[i].IsCulled = true;
            }
        });
        dynamicParentedRenderersArchetype.ParallelForEachState<ObjectDrawRenderStage, RenderEnabledBit, CopyParentTransform>(this,
            static (that, itr, thread, start, end, renderBit, cpt) =>
        {
            RenderManager.CachedComponentDataAccess<RenderEnabledBit> cache = new(that.engine.entityManager);
            for (int i = start; i < end; ++i)
            {
                var parent = cpt[i];
                if (parent.Parent != Entity.Empty)
                {
                    var forceDisabled = renderBit[i].IsForceDisabled();
                    renderBit[i] = cache[parent.Parent];
                    if (forceDisabled)
                        renderBit[i].SetDisabled(true);
                }
            }
        });
        entitiesSharingRenderingArchetype.ParallelForEachState<ObjectDrawRenderStage, RenderEnabledBit, ShareRenderEnabledBit>(this,
            static (that, itr, thread, start, end, renderBits, shareRenderBits) =>
            {
                RenderManager.CachedComponentDataAccess<RenderEnabledBit> cache = new(that.engine.entityManager);
                for (int i = start; i < end; ++i)
                {
                    if (!renderBits[i] && shareRenderBits[i].OtherEntity != Entity.Empty)
                    {
                        renderBits[i] = cache[shareRenderBits[i].OtherEntity];
                    }
                }
            });
        culler.Stop();
        engine.statsManager.Counters.Culling.Add(culler.Elapsed.TotalMilliseconds);

        dirtMeshRenderersArchetype.ParallelForEachArrayState<ObjectDrawRenderStage, MeshRenderer, LocalToWorld, DirtyPosition>(this,
            static (that, itr, thread, start, end, renderers, l2w, dirty) =>
            {
                var meshManager = that.engine.meshManager;
                for (int i = start; i < end; ++i)
                {
                    if (!dirty[i])
                        continue;

                    ref var localToWorld = ref l2w[i];
                    var span = renderers[i];
                    for (int j = 0; j < span.Length; ++j)
                    {
                        var mesh = meshManager.GetMeshByHandle(span[j].MeshHandle);
                        var bounds = mesh.Bounds;
                        var worldBounds = RenderManager.LocalToWorld(new MeshBounds() { box = bounds }, in localToWorld);
                        span[j].WorldBounds = worldBounds;
                    }
                }
            });
    }

    // Collects + sorts the renderers that survived CullEntities (plus the per-renderer frustum test of
    // multi-renderer entities) and builds the set's slot list.
    private void CollectCulled(RenderSet set)
    {
        for (int i = 0; i < count.Length; ++i)
        {
            count[i] = default;
        }
        toRenderArchetype.ParallelForEachArrayState<ObjectDrawRenderStage, MeshRenderer, RenderEnabledBit, LocalToWorld>(this,
            static (that, itr, thread, start, end, renderers, renderBit, l2w) =>
        {
            var layers = that.renderManager.LayersArray;
            int opaque = 0;
            int transparent = 0;
            for (int i = start; i < end; ++i)
            {
                if (!renderBit[i])
                    continue;

                if (renderBit[i].Layer > 0 && layers[renderBit[i].Layer].IsDisabled)
                    continue;

                ref var localToWorld = ref l2w[i];

                var span = renderers[i];
                for (int j = 0; j < span.Length; ++j)
                {
                    if (span[j].Hidden)
                    {
                        span[j].SkipDraw = true;
                        continue;
                    }

                    if (span[j].WorldBounds.box == default)
                    {
                        var mesh = that.engine.meshManager.GetMeshByHandle(span[j].MeshHandle);
                        var bounds = mesh.Bounds;
                        span[j].WorldBounds = RenderManager.LocalToWorld(new MeshBounds() { box = bounds }, in localToWorld);
                    }

                    // Per-renderer frustum culling is only worth it for multi-renderer entities: the entity-level
                    // culling pass (PerformCullingBit) already tested the entity's WorldMeshBounds, and for a
                    // single renderer those bounds are the renderer's bounds, so re-testing here would be redundant.
                    // With multiple renderers the entity bounds are the union of submesh bounds, so individual
                    // submeshes can still be off-screen even when the entity is visible.
                    if (span.Length > 1)
                        span[j].SkipDraw = that._cachedFrustum.Contains(ref span[j].WorldBounds.box) == ContainmentType.Disjoint;
                    else
                        span[j].SkipDraw = false;

                    if (span[j].SkipDraw)
                        continue;

                    if (span[j].Opaque)
                        opaque++;
                    else
                        transparent++;
                }
            }
            that.count[thread] = (opaque + that.count[thread].opaque, transparent + that.count[thread].transparent);
        });
        set.opaque = 0;
        set.transparent = 0;
        for (int i = 0; i < count.Length; ++i)
        {
            set.opaque += count[i].opaque;
            set.transparent += count[i].transparent;
        }
        set.totalToDraw = set.opaque + set.transparent;
        if (set.renderers.Length < set.totalToDraw)
            set.renderers = new MeshRenderer[ArrayGrowth.For(set.totalToDraw)];
        opaqueIndex = 0;
        transparentIndex = set.opaque;
        toRenderArchetype.ForEachArrayState<ObjectDrawRenderStage, MeshRenderer, LocalToWorld, RenderEnabledBit>(this, static (that, itr, thread, start, end, meshRenderers, l2w, render) =>
        {
            var layers = that.renderManager.LayersArray;
            var set = that._cachedRenderSet;
            var resident = that.resident;
            var materials = that.engine.materialManager;
            var localOpaqueIndex = that.opaqueIndex;
            var localTransparentIndex = that.transparentIndex;
            for (int i = start; i < end; ++i)
            {
                if (!render[i])
                    continue;

                if (render[i].Layer > 0 && layers[render[i].Layer].IsDisabled)
                    continue;

                var renderers_ = meshRenderers[i];

                for (int j = 0; j < renderers_.Length; ++j)
                {
                    ref var renderer = ref renderers_[j];
                    if (renderer.SkipDraw)
                        continue;
                    // assigns the slot into the component before it is copied into the set
                    resident.Ensure(ref renderer, itr[i], j, in l2w[i], materials.GetMaterialByHandle(renderer.MaterialHandle).MaterialArrayIndex);
                    if (renderer.Opaque)
                        set.renderers[localOpaqueIndex++] = renderer;
                    else
                        set.renderers[localTransparentIndex++] = renderer;
                }
            }

            that.opaqueIndex = localOpaqueIndex;
            that.transparentIndex = localTransparentIndex;
        });

        sorting.Restart();
        SortByKey(set.renderers, 0, set.opaque);
        SortByKey(set.renderers, set.opaque, set.transparent);
        sorting.Stop();
        engine.statsManager.Counters.Sorting.Add(sorting.Elapsed.TotalMilliseconds);

        set.slotsReady = false;
        set.slotsUploaded = false;
        if (set.totalToDraw > 0)
        {
            if (set.slots.Length < set.totalToDraw)
                set.slots = new uint[ArrayGrowth.For(set.totalToDraw)];
            for (int idx = 0; idx < set.totalToDraw; ++idx)
                set.slots[idx] = (uint)(set.renderers[idx].ResidentSlot - 1);
            set.slotsReady = true;
        }
    }

    private partial struct FilterShadowsDistanceJob : IParallelJob
    {
        // set in auto generated Run method
        public IChunkDataIterator itr;
        public ComponentArrayDataAccess<MeshRenderer> meshRenderers;
        public ComponentDataAccess<LocalToWorld> localToWorld;
        public ComponentDataAccess<RenderEnabledBit> renderBit;

        // custom fields user want to use
        public Vector3 cameraPosition;
        public float shadowDist;
        public Vector4 cascadeSplits;
        public Vector4 cascadeMinRadius;
        public RenderLayerData[] layers;
        public int casterCount;

        public void Execute(int thread, int start, int end)
        {
            int c = 0;
            for (int i = start; i < end; ++i)
            {
                // deliberately NOT the implicit bool (which includes the camera cull written by
                // CollectInto): casters behind/beside the camera or distance-culled for the view must
                // still cast into the visible cascades. Only explicit hiding excludes a caster.
                if (renderBit[i].IsForceDisabled())
                    continue;
                if (renderBit[i].Layer > 0 && layers[renderBit[i].Layer].IsDisabled)
                    continue;
                var span = meshRenderers[i];
                for (int j = 0; j < span.Length; ++j)
                {
                    if (span[j].Hidden || span[j].DontCastShadows || !span[j].Opaque)
                        continue;
                    // closest-point test: a large object (city WMO) whose bounds CENTER is beyond the
                    // shadow distance can still overlap the shadowed range and cast into it.
                    ref readonly var box = ref span[j].WorldBounds.box;
                    float radius = box.Size.Length() * 0.5f;
                    float maxDist = shadowDist + radius;
                    float distSq = (box.Center - cameraPosition).LengthSquared();
                    if (distSq > maxDist * maxDist)
                        continue;
                    if (!BigEnoughToCastShadow(MathF.Sqrt(distSq) - radius, radius, in cascadeSplits, in cascadeMinRadius))
                        continue;
                    c++;
                }
            }

            Interlocked.Add(ref casterCount, c);
        }
    }

    // Sequential (IJob, not IParallelJob): this appends into shadowCasters/shadowCastersData with a
    // shared running casterIndex, which is only correct single-threaded. As an IParallelJob the
    // non-atomic casterIndex++ raced across threads - casters overwrote each other and left gaps holding
    // stale matrices (flickering / wrong-place shadows), and the racy bounds check could write out of
    // range (the random GPU page fault). The "fill sequentially to keep a stable order for batching"
    // requirement also needs single-threaded execution.
    private partial struct FillShadowsJob : IJob
    {
        // set in auto generated Run method
        public IChunkDataIterator itr;
        public ComponentArrayDataAccess<MeshRenderer> meshRenderers;
        public ComponentDataAccess<LocalToWorld> localToWorld;
        public ComponentDataAccess<RenderEnabledBit> render;

        // custom fields user want to use
        public Vector3 cameraPosition;
        public float shadowDist;
        public Vector4 cascadeSplits;
        public Vector4 cascadeMinRadius;
        public RenderLayerData[] layers;
        public MeshRenderer[] shadowCasters;
        public ResidentInstances resident;
        public MaterialManager materials;
        public int shadowCasterCount;
        public int casterIndex;
        public float casterReach; // max distance from the camera to any accepted caster's farthest bounds point

        public void Execute(int start, int end)
        {
            for (int i = start; i < end; ++i)
            {
                // matches FilterShadowsDistanceJob: no camera cull, only explicit hiding excludes a caster
                if (render[i].IsForceDisabled())
                    continue;
                if (render[i].Layer > 0 && layers[render[i].Layer].IsDisabled)
                    continue;
                var span = meshRenderers[i];
                for (int j = 0; j < span.Length; ++j)
                {
                    ref var renderer = ref span[j];
                    if (renderer.Hidden || renderer.DontCastShadows || !renderer.Opaque)
                        continue;
                    ref readonly var box = ref renderer.WorldBounds.box;
                    float radius = box.Size.Length() * 0.5f;
                    float distSq = (box.Center - cameraPosition).LengthSquared();
                    float maxDist = shadowDist + radius;
                    if (distSq > maxDist * maxDist)
                        continue;
                    float dist = MathF.Sqrt(distSq);
                    if (!BigEnoughToCastShadow(dist - radius, radius, in cascadeSplits, in cascadeMinRadius))
                        continue;
                    if (casterIndex >= shadowCasterCount)
                        continue; // a renderer toggled on between the count and fill passes - drop it
                    casterReach = MathF.Max(casterReach, LimitCasterReach(dist + radius, shadowDist));
                    resident.Ensure(ref renderer, itr[i], j, in localToWorld[i], materials.GetMaterialByHandle(renderer.MaterialHandle).MaterialArrayIndex);
                    shadowCasters[casterIndex++] = renderer;
                }
            }
        }
    }

    /// <summary>
    /// Collects the shadow-caster set: every enabled, non-hidden, opaque renderer whose bounds are
    /// within the shadow distance of the camera - WITHOUT the camera frustum cull, so objects behind
    /// or beside the camera (which still cast shadows into the visible cascades) are included. Builds
    /// the caster instancing buffers the same way the camera set does. The reused <see cref="MeshRenderer.WorldBounds"/>
    /// were already refreshed by the main collection pass above.
    /// </summary>
    /// <summary>Whether a caster is big enough for the cascade that shadows its surroundings: the one whose
    /// range holds the caster's nearest point (<paramref name="distanceToSurface"/> from the camera). Small
    /// props far away would only add a few flickering texels to a coarse cascade (see
    /// CascadeShadowMap.CasterMinTexels). Uses the last computed cascades: zero radii (none yet) accept all.</summary>
    internal static bool BigEnoughToCastShadow(float distanceToSurface, float radius, in Vector4 splits, in Vector4 minRadius)
    {
        float min = distanceToSurface <= splits.X ? minRadius.X
            : distanceToSurface <= splits.Y ? minRadius.Y
            : distanceToSurface <= splits.Z ? minRadius.Z
            : minRadius.W;
        return radius >= min;
    }

    private void CollectShadowCasters(RenderLayerData[] layers, Vector3 cameraPosition)
    {
        shadowBuffersReady = false;
        shadowBuffersUploaded = false;
        shadowCasterCount = 0;
        shadowCasterReach = 0;

        float shadowDist = renderManager.ShadowDistance;
        if (shadowDist <= 0)
            return; // shadows are off

        // count first (parallel), so the caster arrays can be sized once
        var cascadeSplits = renderManager.ShadowCascadeSplits;
        var cascadeMinRadius = renderManager.ShadowCascadeMinRadius;
        var preFilterJob = new FilterShadowsDistanceJob()
        {
            cameraPosition = cameraPosition,
            shadowDist = shadowDist,
            cascadeSplits = cascadeSplits,
            cascadeMinRadius = cascadeMinRadius,
            layers = layers,
        };
        preFilterJob.Run(toRenderArchetype);
        shadowCasterCount = preFilterJob.casterCount;
        if (shadowCasterCount == 0)
            return;

        if (shadowCasters.Length < shadowCasterCount)
            shadowCasters = new MeshRenderer[ArrayGrowth.For(shadowCasterCount)];

        // fill sequentially to keep a stable order for batching
        var job = new FillShadowsJob()
        {
            cameraPosition = cameraPosition,
            shadowDist = shadowDist,
            cascadeSplits = cascadeSplits,
            cascadeMinRadius = cascadeMinRadius,
            layers = layers,
            shadowCasters = shadowCasters,
            resident = resident,
            materials = engine.materialManager,
            shadowCasterCount = shadowCasterCount,
            casterIndex = 0
        };
        job.Run(toRenderArchetype);
        shadowCasterCount = job.casterIndex;
        shadowCasterReach = job.casterReach;

        if (shadowCasterCount == 0)
            return;

        SortByKey(shadowCasters, 0, shadowCasterCount);

        if (shadowSlots.Length < shadowCasterCount)
        {
            shadowSlots = new uint[ArrayGrowth.For(shadowCasterCount)];
            shadowCasterSpheres = new Vector4[ArrayGrowth.For(shadowCasterCount)];
        }
        for (int idx = 0; idx < shadowCasterCount; ++idx)
        {
            shadowSlots[idx] = (uint)(shadowCasters[idx].ResidentSlot - 1);
            ref readonly var casterBox = ref shadowCasters[idx].WorldBounds.box;
            var casterCenter = (casterBox.Minimum + casterBox.Maximum) * 0.5f;
            shadowCasterSpheres[idx] = new Vector4(casterCenter, (casterBox.Maximum - casterCenter).Length());
        }
        shadowBuffersReady = true;
    }

    /// <summary>Uploads the global per-frame instancing buffers (built in <see cref="CollectInto"/>) once, on the first <see cref="Render"/> call that uses the set this frame.</summary>
    private void EnsureGlobalBuffersUploaded(EngineCommandList cl, RenderSet set)
    {
        if (set.slotsUploaded || !set.slotsReady)
            return;
        set.slotsBuffer = cl.UploadTransientBuffer((ReadOnlySpan<uint>)set.slots.AsSpan(0, set.totalToDraw));
        set.slotsUploaded = true;
    }

    /// <summary>Uploads the shadow-caster instancing buffers once per frame, on the first shadow draw.</summary>
    private void EnsureShadowBuffersUploaded(EngineCommandList cl)
    {
        if (shadowBuffersUploaded || !shadowBuffersReady)
            return;
        shadowSlotsBuffer = cl.UploadTransientBuffer((ReadOnlySpan<uint>)shadowSlots.AsSpan(0, shadowCasterCount));
        shadowBuffersUploaded = true;
    }

    // Scratch buffers for the radix sort, reused across frames and sets (sorting is single-threaded
    // here, so sharing them is safe). Grown to the largest range sorted.
    private ulong[] sortKeysA = new ulong[1];
    private ulong[] sortKeysB = new ulong[1];
    private int[] sortIndicesA = new int[1];
    private int[] sortIndicesB = new int[1];
    private MeshRenderer[] sortRenderersTmp = new MeshRenderer[1];

    /// <summary>
    /// Sorts <paramref name="renderers"/> over
    /// [start, start+count) by the precomputed <see cref="MeshRenderer.SortKey"/> using an LSD radix
    /// sort. The key already encodes opaque>shader>pipeline>material>mesh>submesh, so a plain ascending
    /// sort of the 64-bit key yields the batchable draw order. Only 8-byte keys + 4-byte indices are
    /// shuffled per pass; the MeshRenderers move once (final gather).
    /// </summary>
    private void SortByKey(MeshRenderer[] renderers, int start, int count)
    {
        if (count <= 1)
            return;

        if (sortKeysA.Length < count)
        {
            sortKeysA = new ulong[ArrayGrowth.For(count)];
            sortKeysB = new ulong[ArrayGrowth.For(count)];
            sortIndicesA = new int[ArrayGrowth.For(count)];
            sortIndicesB = new int[ArrayGrowth.For(count)];
            sortRenderersTmp = new MeshRenderer[ArrayGrowth.For(count)];
        }

        var keys = sortKeysA;
        var idx = sortIndicesA;
        for (int i = 0; i < count; ++i)
        {
            keys[i] = renderers[start + i].SortKey.Value;
            idx[i] = i;
        }

        // LSD radix over 8 bytes, ping-ponging between A and B. Bytes whose digit is uniform across
        // all keys (e.g. the opaque bit, which is constant within an opaque- or transparent-only range)
        // are skipped without a scatter, so high bytes are essentially free.
        var keysSrc = sortKeysA;
        var keysDst = sortKeysB;
        var idxSrc = sortIndicesA;
        var idxDst = sortIndicesB;
        Span<int> hist = stackalloc int[256];
        for (int shift = 0; shift < 64; shift += 8)
        {
            hist.Clear();
            for (int i = 0; i < count; ++i)
                hist[(int)((keysSrc[i] >> shift) & 0xFF)]++;

            // all keys share this digit -> already ordered for this pass, skip the scatter
            if (hist[(int)((keysSrc[0] >> shift) & 0xFF)] == count)
                continue;

            int sum = 0;
            for (int b = 0; b < 256; ++b)
            {
                int c = hist[b];
                hist[b] = sum;
                sum += c;
            }

            for (int i = 0; i < count; ++i)
            {
                int b = (int)((keysSrc[i] >> shift) & 0xFF);
                int dst = hist[b]++;
                keysDst[dst] = keysSrc[i];
                idxDst[dst] = idxSrc[i];
            }

            (keysSrc, keysDst) = (keysDst, keysSrc);
            (idxSrc, idxDst) = (idxDst, idxSrc);
        }

        // idxSrc now holds the sorted permutation (over [0, count)); gather payloads once, then copy back.
        for (int i = 0; i < count; ++i)
            sortRenderersTmp[i] = renderers[start + idxSrc[i]];
        Array.Copy(sortRenderersTmp, 0, renderers, start, count);
    }

    // per-caster visibility for the cascade being drawn (see RenderShadowCascade)
    private bool[] cascadeVisible = new bool[1];
    // compact caster bounding spheres (xyz = center, w = radius), built with the caster set: the
    // per-cascade test reads 16 bytes per caster instead of striding through the MeshRenderers
    private Vector4[] shadowCasterSpheres = new Vector4[1];

    /// <summary>
    /// Draws the shadow casters into one cascade, culled against that cascade's light view-projection.
    /// Without depth clamping the GPU clips everything outside the cascade's ortho volume anyway, so
    /// this changes no pixel: it only stops every caster being recorded and vertex-processed four times
    /// (the near cascades cover a small fraction of the caster set). Nothing is copied: each instanced
    /// batch is split into runs of visible casters that index the shared caster buffers directly.
    /// </summary>
    internal void RenderShadowCascade(EngineCommandList cl, int cascade, in Matrix lightViewProjection, float minCasterRadius)
    {
        if (gpuScene != null)
        {
            if (gpuDispatched)
                gpuScene.Draw(cl, ShaderPassType.Depth, 1 + cascade, false);
            return;
        }

        if (!shadowBuffersReady || shadowCasterCount == 0)
            return;

        if (cascadeVisible.Length < shadowCasterCount)
            cascadeVisible = new bool[ArrayGrowth.For(shadowCasterCount)];
        // sphere vs the 6 planes (normals point inward): conservative, a sphere encloses its box
        var frustum = new BoundingFrustum(lightViewProjection);
        Span<TheMaths.Plane> planes = stackalloc TheMaths.Plane[6];
        for (int p = 0; p < 6; ++p)
            planes[p] = frustum.GetPlane(p);
        var spheres = shadowCasterSpheres;
        int visibleCount = 0;
        for (int i = 0; i < shadowCasterCount; ++i)
        {
            var s = spheres[i];
            var center = new Vector3(s.X, s.Y, s.Z);
            bool visible = s.W >= minCasterRadius;
            for (int p = 0; visible && p < 6; ++p)
            {
                if (Vector3.Dot(planes[p].Normal, center) + planes[p].D < -s.W)
                {
                    visible = false;
                    break;
                }
            }
            cascadeVisible[i] = visible;
            if (visible)
                visibleCount++;
        }
        if (visibleCount == 0)
            return;

        EnsureShadowBuffersUploaded(cl);
        RenderRange(cl, ShaderPassType.Depth, shadowCasters, 0, shadowCasterCount, false, shadowSlotsBuffer,
            visibleCount == shadowCasterCount ? null : cascadeVisible);
    }

    private RenderSet SelectSet(ICamera camera)
        => sceneSetActive && ReferenceEquals(camera, engine.cameraManger.SceneViewCamera) ? sceneSet : mainSet;

    public void Render(RenderPoint point, EngineCommandList commandList, ICamera camera)
    {
        // Cascaded shadow map: draw the dedicated camera-frustum-independent caster set (see
        // CollectShadowCasters) into the cascade depth target. The orchestrator has swapped
        // SceneData's view/projection for the light's ortho matrices. Reuses the Depth pass.
        if (point == RenderPoint.Shadow)
        {
            if (gpuScene != null)
            {
                if (gpuDispatched)
                    gpuScene.Draw(commandList, ShaderPassType.Depth, 1, false);
                return;
            }
            EnsureShadowBuffersUploaded(commandList);
            RenderRange(commandList, ShaderPassType.Depth, shadowCasters, 0, shadowCasterCount, false, shadowSlotsBuffer);
            return;
        }

        // GPU mode: the game camera (and a scene view sharing its culling) draws the GPU-culled view 0;
        // a scene view culling with its own camera still uses its CPU-collected set
        if (gpuScene != null && !(sceneSetActive && ReferenceEquals(camera, engine.cameraManger.SceneViewCamera)))
        {
            if (!gpuDispatched)
                return;
            if (point == RenderPoint.Opaque)
            {
                commandList.Native.SetDepthStateOverride(Veldrid.ComparisonKind.Equal, false);
                gpuScene.Draw(commandList, ShaderPassType.Forward, 0, false);
                commandList.Native.SetDepthStateOverride(null, null);
            }
            else if (point == RenderPoint.Transparent)
                gpuScene.Draw(commandList, ShaderPassType.Forward, 0, true);
            else if (point == RenderPoint.DepthPrepass)
                gpuScene.Draw(commandList, ShaderPassType.Depth, 0, false);
            return;
        }

        var set = SelectSet(camera);
        EnsureGlobalBuffersUploaded(commandList, set);
        if (point == RenderPoint.Opaque)
        {
            // these exact opaque objects were just rendered into the depth prepass, so their final
            // depth is already in the buffer. Shade each visible pixel exactly once with Equal +
            // depth-write-off (no redundant writes; write-off also keeps early-Z on for the cutout
            // shaders that discard, which Metal would otherwise force to late-Z). gl_Position is
            // declared invariant so the prepass and forward depths match exactly.
            commandList.Native.SetDepthStateOverride(Veldrid.ComparisonKind.Equal, false);
            RenderRange(commandList, ShaderPassType.Forward, set.renderers, 0, set.opaque, false, set.slotsBuffer);
            commandList.Native.SetDepthStateOverride(null, null);
        }
        else if (point == RenderPoint.Transparent)
            RenderRange(commandList, ShaderPassType.Forward, set.renderers, set.opaque, set.totalToDraw, true, set.slotsBuffer);
        else if (point == RenderPoint.DepthPrepass)
            RenderRange(commandList, ShaderPassType.Depth, set.renderers, 0, set.opaque, false, set.slotsBuffer);
    }

    // Every batch in a range reads the GPU-resident instance arrays (ResidentInstances) through the
    // range's slot list (uploaded once via EnsureGlobalBuffersUploaded); each batch just offsets
    // into the list via firstInstance. The range is only entered with renderers present, which
    // guarantees the list was built and uploaded - an empty range returns immediately.
    private void RenderRange(EngineCommandList cl, ShaderPassType shaderPassType,
        MeshRenderer[] renderers, int start, int end, bool transparent, INativeBuffer? slotsBuffer,
        bool[]? visible = null)
    {
        if (start >= end)
            return;

        cl.InsertDebugMarker(transparent ? "  Rendering translucent" : "  Rendering opaque");
        drawing.Restart();
        // The instancing SSBOs are identical for every batch in this range, so bind them once as
        // persistent buffers instead of re-queuing them per batch (each SetMaterial then resolves them
        // without SetBuffer calls). Cleared at the end of the range so they never leak into the next
        // range or other stages (ImGui, post).
        cl.SetPersistentBuffer(ShaderUniforms.InstancingModels, resident.Models);
        cl.SetPersistentBuffer(ShaderUniforms.InstancingInverseModels, resident.InverseModels);
        cl.SetPersistentBuffer(ShaderUniforms.InstancingObjectIndices, resident.ObjectIndices);
        cl.SetPersistentBuffer(ShaderUniforms.InstancingDrawData, resident.DrawData);
        cl.SetPersistentBuffer(ShaderUniforms.InstancingMaterialIndex, resident.MaterialIndices);
        cl.SetPersistentBuffer(ShaderUniforms.InstanceSlots, slotsBuffer!);

        // Nothing is per-draw in the bindless / global-buffer path: every object reads its transform,
        // per-object ints and material row through the set-1 instancing SSBOs (bound once above) and
        // set-3 globals, indexed by gl_InstanceIndex; textures are bindless. So set 1 (= the MaterialData
        // SSBO + those instancing buffers) is CONSTANT within a shader. We therefore bind set 1 only when
        // the shader changes, switch just the pipeline on a variant change, and otherwise go straight
        // from mesh bind to draw. The list is sorted shader>pipeline>mesh>submesh, so these are runs.
        IShaderPass? lastPass = null;
        global::TheEngine.Resources.Pipeline? lastPipeline = null;
        for (int i = start; i < end; ++i)
        {
            var mr = renderers[i];
            var material = engine.materialManager.GetMaterialByHandle(mr.MaterialHandle);
            var mesh = engine.meshManager.GetMeshByHandle(mr.MeshHandle);

            var shaderInstanced = material.GetShaderPass(shaderPassType);
            var meshId = mr.SubMeshId;

            var toBatch = 0;
            {
                int j = i + 1;
                while (j < end && renderers[j].MeshHandle == mr.MeshHandle &&
                       renderers[j].SubMeshId == mr.SubMeshId &&
                       renderers[j].MaterialHandle == mr.MaterialHandle)
                {
                    toBatch++;
                    j++;
                }
            }

            // culled range (a shadow cascade): skip batches with no visible instance before any lookup or bind
            if (visible != null && Array.IndexOf(visible, true, i, toBatch + 1) < 0)
            {
                i += toBatch;
                continue;
            }

            // A renderer whose material was never registered keeps MaterialArrayIndex == -1 (e.g. a model
            // with 0 materials such as a particle-emitter doodad). The shader indexes materials[matIndex],
            // so -1 is a negative out-of-bounds SSBO read = GPU page fault on MoltenVK. Skip the whole
            // batch (the shader also clamps as a backstop). i += toBatch keeps the outer loop's stride.
            if (material.MaterialArrayIndex < 0)
            {
                i += toBatch;
                continue;
            }

            if (!ReferenceEquals(shaderInstanced, lastPass))
            {
                // profiling: close the previous shader's GPU section (no-op unless THEENGINE_PROFILE)
                if (lastPass is global::TheEngine.Vulkan.VulkanShaderPass profiledPass)
                    cl.GpuProfileMarker(profiledPass.ShaderName);
                // shader changed: (re)bind the pipeline AND set 1 (MaterialData SSBO + instancing)
                cl.SetMaterial(material, shaderInstanced!);
                lastPass = shaderInstanced;
                lastPipeline = material.Pipeline;
            }
            else if (!ReferenceEquals(material.Pipeline, lastPipeline))
            {
                // same shader, different pipeline variant: switch pipeline only. Set 1 is unchanged
                // (a shader has one MaterialData layout/buffer), so it stays bound from above.
                cl.SetPipeline(material, shaderInstanced!);
                lastPipeline = material.Pipeline;
            }

            // this batch's slice starts at firstInstance = i, and gl_InstanceIndex = firstInstance +
            // gl_InstanceID addresses the instancing SSBOs directly. DrawIndexedInstanced binds the
            // mesh's vertex/index buffers only when the mesh actually changes, so a run reduces to
            // "switch mesh -> draw".
            if (visible == null)
                cl.DrawIndexedInstanced(mesh, meshId, toBatch + 1, firstInstance: i);
            else
            {
                // one draw per run of visible instances: they index the shared instancing buffers directly
                int batchEnd = i + toBatch + 1;
                for (int k = i; k < batchEnd; ++k)
                {
                    if (!visible[k])
                        continue;
                    int runStart = k;
                    while (k + 1 < batchEnd && visible[k + 1])
                        k++;
                    cl.DrawIndexedInstanced(mesh, meshId, k - runStart + 1, firstInstance: runStart);
                }
            }

            i += toBatch;
        }
        if (lastPass is global::TheEngine.Vulkan.VulkanShaderPass lastProfiledPass)
            cl.GpuProfileMarker(lastProfiledPass.ShaderName);
        cl.ClearPersistentBuffers();
        drawing.Stop();
        engine.statsManager.Counters.Drawing.Add(drawing.Elapsed.TotalMilliseconds);
    }

    public void EndFrame()
    {
        // slot owners outlive the frame: object picking reads back a resident slot from the
        // picking attachment and resolves it through EntityAtIndex later.
    }

    public void Dispose()
    {
        gpuScene?.Dispose();
        resident.Dispose();
    }
}
