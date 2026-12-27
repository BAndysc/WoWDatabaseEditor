using System.Buffers;
using System.Collections;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using SixLabors.ImageSharp.PixelFormats;
using TheEngine.Resources;
using TheEngine;
using TheEngine.Components;
using TheEngine.Data;
using TheEngine.ECS;
using TheEngine.Entities;
using TheEngine.Handles;
using TheEngine.Interfaces;
using TheEngine.Managers;
using TheEngine.PhysicsSystem;
using TheEngine.Utils;
using TheMaths;
using Veldrid;
using WDE.MapRenderer.Managers.Entities;
using WDE.MapRenderer.StaticData;
using Constants = WDE.MapRenderer.StaticData.Constants;
using WDE.MpqReader;
using WDE.MpqReader.DBC;
using WDE.MpqReader.Readers;
using WDE.MpqReader.Structures;
using Pipeline = TheEngine.Resources.Pipeline;

namespace WDE.MapRenderer.Managers
{
    public class ChunkInstance
    {
        public int X { get; }
        public int Z { get; }
        public ITexture splatMapTex;
        public ITexture holesMapTex;
        // Bindless terrain path only: GetBindlessIndex() stores a plain int in chunkToSplatIdx,
        // which doesn't keep the underlying texture alive - hold a strong reference here for as
        // long as the chunk is loaded, or the texture can be GC'd while still in the bindless
        // descriptor array and sampling it faults the GPU.
        public List<ITexture> bindlessSplatTextures = new();
        // Heights + chunkToSplat now live in shared STATIC set-3 global buffers (ChunkManager owns
        // them); a chunk holds only its slot start offsets and frees them on unload. -1 = unallocated.
        public int heightsOffset = -1;
        public int splatOffset = -1;
        public float[,] heights;
        public Material<ChunkManager.LitMaterialData_t>? material;
        public bool terrainLoaded;
        public CancellationTokenSource? loading = new CancellationTokenSource();
        public uint[,] areaIds = new uint[16,16];
        // for the ground clutter, 128x128 squares: height of the middle and the GroundEffectTexture
        public float[]? middleHeights;
        public uint[]? groundEffects;
        // the liquids of each of the 16x16 chunks of the tile
        public MH2OLiquidChunk[]? liquids;
        public Task? chunkLoading;
        // the folder of the map laid over the open one from which the tile is, null = of the open map itself
        public string? swappedFrom;

        // Objects (M2/WMO) load only in the inner ring; the placements are retained so a chunk can be
        // upgraded/downgraded as it crosses the ring without re-reading the ADT.
        public M2PlacementData[]? m2Placements;
        public WorldMapObjectPlacementData[]? wmoPlacements;
        public bool objectsLoaded;
        public bool modulesLoaded;
        public bool objectsBusy;            // an object load is in flight
        public bool objectsUnloading;       // a downgrade is in flight
        public Task? objectsTask;           // latest in-flight object op (load or downgrade), awaited before the next
        public CancellationTokenSource? objectsCts;

        public Entity terrainEntity;
        public Entity groupNode;
        public List<IMesh> meshes = new();
        public List<M2Id> mdx = new();
        public List<WmoId> wmos = new();

        public const int SquaresInRow = Constants.ChunksInBlockX * 8;

        /// <summary>Height of a corner of one of 16x16 cells. Rows go along X, columns along Y, both 0-8.</summary>
        public float GetCornerHeight(int cellRow, int cellColumn, int row, int column)
            => heights[(15 - cellRow) * 9 + 8 - row, (15 - cellColumn) * 9 + 8 - column];

        public ChunkInstance(int x, int z)
        {
            X = x;
            Z = z;
        }

        public Vector3 MiddlePoint => ((X, Z).ChunkToWoWPosition() - new Vector3(Constants.BlockSize / 2, Constants.BlockSize / 2, 0));

        public void Dispose(ITextureManager textureManager,
            IStaticGlobalBuffer<Vector4> heightsGlobalBuffer,
            IStaticGlobalBuffer<Int4> chunkToSplatGlobalBuffer)
        {
            textureManager.DisposeTexture(splatMapTex);
            textureManager.DisposeTexture(holesMapTex);
            if (heightsOffset >= 0)
            {
                heightsGlobalBuffer.Free(heightsOffset);
                heightsOffset = -1;
            }
            if (splatOffset >= 0)
            {
                chunkToSplatGlobalBuffer.Free(splatOffset);
                splatOffset = -1;
            }
        }

        public uint GetAreaId(Vector3 wowPosition)
        {
            var chunkPosition = (X, Z).ChunkToWoWPosition();
            var relativePosition = chunkPosition - wowPosition;
            var x = Math.Clamp((int)(relativePosition.X / Constants.ChunkSize), 0, 63);
            var y = Math.Clamp((int)(relativePosition.Y / Constants.ChunkSize), 0, 63);
            return areaIds[x, y];
        }
    }

    public class ChunkManager : System.IDisposable
    {
        private readonly IEntityManager entityManager;
        private readonly IGameProperties gameProperties;
        // snapshot of IGameProperties.DontLoadDoodads (skips WMO interior doodads only; ADT M2
        // placements always load) for this view session: chunks loaded before and after a
        // mid-session toggle must agree, so the change applies when a 3D view reopens
        private readonly bool dontLoadDoodads;
        private readonly ITextureManager textureManager;
        private readonly IMeshManager meshManager;
        private readonly WoWTextureManager woWTextureManager;
        private readonly WoWMeshManager woWMeshManager;
        private readonly IMaterialManager materialManager;
        private readonly IGameFiles gameFiles;
        private readonly CameraManager cameraManager;
        private readonly IRenderManager renderManager;
        private readonly MdxManager mdxManager;
        private readonly WmoManager wmoManager;
        private readonly WorldManager worldManager;
        private readonly Lazy<LoadingManager> loadingManager;
        private readonly ModuleManager moduleManager;
        private readonly RaycastSystem raycastSystem;
        private readonly DbcManager dbcManager;
        private readonly Engine engine;
        private readonly IGameContext gameContext;
        private readonly Archetypes archetypes;
        private HashSet<(int, int)> loadedChunks = new();
        private List<ChunkInstance> chunks = new();
        private Dictionary<(int, int), ChunkInstance> chunksXY = new();

        // WMO/M2 placements are refcounted across chunks (loadedM2s/loadedWmos), so these stay flat/global
        // rather than nested per Chunk[x,z]
        private Entity chunksRoot;
        private Entity wmoGroupNode;
        private Entity m2GroupNode;

        // for making entities of what was loaded, shared by all the tiles which load
        private readonly LoadBudget loadBudget;

        // Chebyshev chunk radius from the camera's chunk: terrain loads wide, object spawns only near.
        private const int TerrainLoadRadius = 3;
        private const int ObjectsLoadRadius = 1;

        // Caps concurrent heavy loads. Loading is latency-bound (each model crosses several frame-synced
        // EnterGameLoop hops), so more in-flight overlaps that latency; the ceiling is the render thread.
        private const int MaxConcurrentPrepares = 48;
        private readonly SemaphoreSlim prepareGate = new(MaxConcurrentPrepares);

        private readonly Dictionary<FileId, Task<MdxManager.MdxInstance?>> preparedM2s = new();

        /// <summary>The same tree stands in a thousand places: only the first of them waits in the queue.</summary>
        private ValueTask<MdxManager.MdxInstance?> PrepareM2(FileId path)
        {
            if (mdxManager.IsM2MeshKnown(path))
                return mdxManager.LoadM2Mesh(path);
            if (preparedM2s.TryGetValue(path, out var inProgress))
                return new(inProgress);
            var task = PrepareM2InTurn(path);
            if (!task.IsCompleted)
                preparedM2s[path] = task;
            return new(task);
        }

        private async Task<MdxManager.MdxInstance?> PrepareM2InTurn(FileId path)
        {
            await prepareGate.WaitAsync();
            try { return await mdxManager.LoadM2Mesh(path); }
            finally
            {
                prepareGate.Release();
                preparedM2s.Remove(path);
            }
        }

        private async ValueTask<WmoManager.WmoInstance?> PrepareWmo(FileId path)
        {
            await prepareGate.WaitAsync();
            try { return await wmoManager.LoadWorldMapObject(path); }
            finally { prepareGate.Release(); }
        }

        private bool LoadBudgetExceeded() => loadBudget.IsExceeded();

        private Entity EnsureChunksRoot()
        {
            if (chunksRoot == Entity.Empty)
                chunksRoot = entityManager.CreateEntity(archetypes.GroupArchetype, "Chunks"u8);
            return chunksRoot;
        }

        private Entity EnsureWmoGroupNode()
        {
            if (wmoGroupNode == Entity.Empty)
            {
                wmoGroupNode = entityManager.CreateEntity(archetypes.GroupArchetype, "WMO"u8);
                entityManager.SetParent(wmoGroupNode, EnsureChunksRoot());
            }
            return wmoGroupNode;
        }

        private Entity EnsureM2GroupNode()
        {
            if (m2GroupNode == Entity.Empty)
            {
                m2GroupNode = entityManager.CreateEntity(archetypes.GroupArchetype, "M2"u8);
                entityManager.SetParent(m2GroupNode, EnsureChunksRoot());
            }
            return m2GroupNode;
        }

        private bool renderGrid;
        private bool RenderGrid
        {
            get => renderGrid;
            set
            {
                if (renderGrid == value)
                    return;
                
                renderGrid = value;
                foreach (var chunk in chunks)
                {
                    if (chunk.material == null)
                        continue;
                    // preserve the per-tile heights/splat offsets; only toggle showGrid
                    LitMaterialData_t data = chunk.material.MaterialData;
                    data.showGrid = value ? 1 : 0;
                    chunk.material.SetMaterialData(ref data);
                }
            }
        }

        private bool renderTerrain = true;
        public bool RenderTerrain
        {
            get => renderTerrain;
            set
            {
                if (renderTerrain == value)
                    return;
                renderTerrain = value;
                foreach (var chunk in chunks)
                    if (chunk.terrainEntity != Entity.Empty)
                        chunk.terrainEntity.SetForceDisabledRendering(entityManager, !value);
            }
        }

        private void PosToChunkHeightCoords(Vector3 wowPosition, out (int, int) chunk, out int xIndex, out int yIndex)
        {
            chunk = wowPosition.WoWPositionToChunk();
            var chunkInitPos = chunk.ChunkToWoWPosition();
            var posWithInChunk = chunkInitPos - wowPosition;
            int xInt = 533 - (int)Math.Clamp(posWithInChunk.X, 0, 533);
            int yInt = 533 - (int)Math.Clamp(posWithInChunk.Y, 0, 533);
            int maxIndex = Constants.ChunksInBlockX * 9 - 1;
            xIndex = Math.Clamp((int)(xInt / 533.0 * maxIndex), 0, maxIndex);
            yIndex = Math.Clamp((int)(yInt / 533.0 * maxIndex), 0, maxIndex);
        }
        
        private List<(Entity, Vector3)> outRaycast = new();
        public float? HeightAtPosition(float x, float y, float? closestToZ)
        {
            var origin = new Vector3(x, y, closestToZ ?? 4000);
            raycastSystem.RaycastAll(new Ray(origin.WithZ(4000), Vectors.Down), origin, outRaycast, Collisions.COLLISION_MASK_STATIC);
            if (outRaycast.Count > 0)
            {
                float minDiff = float.MaxValue;
                float bestHeight = 0;
                for (int i = 0; i < outRaycast.Count; ++i)
                {
                    var diff = Math.Abs(outRaycast[i].Item2.Z - origin.Z);
                    if (diff < minDiff)
                    {
                        minDiff = diff;
                        bestHeight = outRaycast[i].Item2.Z;
                    }
                }
                outRaycast.Clear();
                return bestHeight;
            }

            return null;

            // var ret = raycastSystem.Raycast(new Ray(new Vector3(x, y, 4000), Vector3.Down), null, false, Collisions.COLLISION_MASK_STATIC);
            // if (ret.HasValue)
            //     return ret.Value.Item2.Z;
            // return null;
        }
        
        /// <summary>How high the liquid of the ground (the sea, a lake, lava) stands over a place, null when the place is
        /// not under any or the ground is not loaded. Not that of buildings.</summary>
        public float? LiquidLevelOver(Vector3 position)
        {
            var tile = position.WoWPositionToChunk();
            if (!chunksXY.TryGetValue(tile, out var chunk) || chunk.liquids is not { } liquids)
                return null;
            var relative = tile.ChunkToWoWPosition() - position;
            int chunkY = Math.Clamp((int)(relative.X / Constants.ChunkSize), 0, Constants.ChunksInBlockY - 1);
            int chunkX = Math.Clamp((int)(relative.Y / Constants.ChunkSize), 0, Constants.ChunksInBlockX - 1);
            var instances = liquids[chunkY * Constants.ChunksInBlockX + chunkX].LiquidInstances;
            if (instances == null)
                return null;
            // which of the 8x8 squares of the chunk
            int squareY = (int)((relative.X - chunkY * Constants.ChunkSize) / Constants.UnitSize);
            int squareX = (int)((relative.Y - chunkX * Constants.ChunkSize) / Constants.UnitSize);
            float? lowest = null;
            for (int i = 0; i < instances.Length; ++i)
            {
                ref readonly var liquid = ref instances[i];
                int x = squareX - liquid.X_Offset;
                int y = squareY - liquid.Y_Offset;
                if (x < 0 || y < 0 || x >= liquid.Width || y >= liquid.Height || !liquid.RenderBitArray[y * liquid.Width + x])
                    continue;
                float level = liquid.HeightMap is { } heights && !liquid.IsSingleHeight ? heights[y * (liquid.Width + 1) + x] : liquid.MinHeightLevel;
                if (level > position.Z && (lowest == null || level < lowest))
                    lowest = level;
            }
            return lowest;
        }

        private float? FastHeightAtPosition(float x, float y)
        {
            Vector3 wowPos = new Vector3(x, y, 0);
            PosToChunkHeightCoords(wowPos, out var chunk, out int xIndex, out int yIndex);

            if (!chunksXY.TryGetValue(chunk, out var c))
                return null;

            return c.heights[xIndex, yIndex];
        }

        private ShaderHandle shader;
        private Pipeline pipeline;
        private Pipeline pipelineWithoutHoles;

        // Static set-3 global buffers shared by every loaded terrain tile (one slot per tile). Bindings
        // must match lit.vert: 3 = heightsNormal, 4 = chunkToSplat. Each tile's vertex data is a fixed
        // size, so the slab allocator hands out uniform slots; the slot start offset is baked into the
        // tile's LitMaterialData_t (heightsOffset / splatOffset).
        private const uint HeightsGlobalBinding = 3;
        private const uint ChunkToSplatGlobalBinding = 4;
        private const int HeightsSlotElements = Constants.VerticesInChunk * Constants.ChunksInBlock;
        // for each chunk: the textures of its layers, their height textures, and how much the heights count (see lit.vert)
        private const int SplatElementsPerChunk = 4;
        private const int ChunkToSplatSlotElements = Constants.ChunksInBlock * SplatElementsPerChunk;
        private readonly IStaticGlobalBuffer<Vector4> heightsGlobalBuffer;
        private readonly IStaticGlobalBuffer<Int4> chunkToSplatGlobalBuffer;

        public ChunkManager(IEntityManager entityManager,
            IGameProperties gameProperties,
            ITextureManager textureManager,
            IMeshManager meshManager,
            WoWTextureManager woWTextureManager,
            WoWMeshManager woWMeshManager,
            IMaterialManager materialManager,
            IGameFiles gameFiles,
            CameraManager cameraManager,
            IRenderManager renderManager,
            MdxManager mdxManager,
            WmoManager wmoManager,
            WorldManager worldManager,
            IGameContext gameContext,
            Archetypes archetypes,
            Lazy<LoadingManager> loadingManager,
            ModuleManager moduleManager,
            RaycastSystem raycastSystem,
            DbcManager dbcManager,
            LoadBudget loadBudget,
            Engine engine)
        {
            this.loadBudget = loadBudget;
            this.entityManager = entityManager;
            this.gameProperties = gameProperties;
            dontLoadDoodads = gameProperties.DontLoadDoodads;
            this.textureManager = textureManager;
            this.meshManager = meshManager;
            this.woWTextureManager = woWTextureManager;
            this.woWMeshManager = woWMeshManager;
            this.materialManager = materialManager;
            this.gameFiles = gameFiles;
            this.cameraManager = cameraManager;
            this.renderManager = renderManager;
            this.mdxManager = mdxManager;
            this.wmoManager = wmoManager;
            this.worldManager = worldManager;
            this.gameContext = gameContext;
            this.archetypes = archetypes;
            this.loadingManager = loadingManager;
            this.moduleManager = moduleManager;
            this.raycastSystem = raycastSystem;
            this.dbcManager = dbcManager;
            this.engine = engine;

            shader = engine.ShaderManager.LoadShader("data/lit.json");
            pipeline = CreateTerrainPipeline();
            pipelineWithoutHoles = CreateTerrainPipeline();
            pipelineWithoutHoles.Solid = true;

            Pipeline CreateTerrainPipeline() => engine.PipelineManager.CreatePipeline(shader, PrimitiveTopology.TriangleList, new GraphicsPipelineDescription()
            {
                BlendState = BlendStateDescription.SingleDisabled,
                DepthStencilState = DepthStencilStateDescription.DepthOnlyLessEqual,
                RasterizerState = RasterizerStateDescription.Front
            }, false);

            // TerrainLoadRadius gives a (2r+1)^2 = 49-tile window; size the slab for that plus a little
            // slack so the common case never reallocs (it still grows on demand if exceeded).
            const int initialTileSlots = 64;
            heightsGlobalBuffer = engine.CreateStaticGlobalBuffer<Vector4>(HeightsGlobalBinding, HeightsSlotElements, initialTileSlots);
            chunkToSplatGlobalBuffer = engine.CreateStaticGlobalBuffer<Int4>(ChunkToSplatGlobalBinding, ChunkToSplatSlotElements, initialTileSlots);
        }

        /// <summary>The color painted on a vertex of the ground as one number, the way lit.vert reads it</summary>
        private static float PackVertexColor(byte[]? colors, int vertex)
        {
            if (colors == null)
                return NeutralPackedColor;
            // blue, green, red
            return colors[vertex * 4 + 2] + colors[vertex * 4 + 1] * 256 + colors[vertex * 4] * 65536;
        }

        private const float NeutralPackedColor = AdtChunk.NeutralVertexColor * (1 + 256 + 65536);

        private static string GetHeightTexturePath(string texturePath)
        {
            const string extension = ".blp";
            return texturePath.EndsWith(extension, StringComparison.OrdinalIgnoreCase)
                ? string.Concat(texturePath.AsSpan(0, texturePath.Length - extension.Length), "_h", extension)
                : texturePath + "_h";
        }

        [StructLayout(LayoutKind.Sequential, Pack = 4)]
        public struct LitMaterialData_t
        {
            public int showGrid;
            public int heightsOffset;  // start offset of this tile's slot in heightsGlobalBuffer (set 3, binding 3)
            public int splatOffset;    // start offset of this tile's slot in chunkToSplatGlobalBuffer (set 3, binding 4)
            public BindlessTextureId splatTexIndex;  // bindless index of the per-tile splat/alpha atlas
            public BindlessTextureId holesTexIndex;  // bindless index of the per-tile holes atlas
            public int padding0;
            public int padding1;
            public int padding2;
        };

        public ValueTask LoadChunk(int y, int x, bool now)
        {
            if (y < 0 || y >= 64 || x < 0 || x >= 64)
                return ValueTask.CompletedTask;

            // the map says which tiles it has: the others are not asked for (and none is, until the map is read)
            if (!worldManager.IsChunkPresent(x, y, out _))
                return ValueTask.CompletedTask;

            if (!loadedChunks.Add((y, x)))
                return ValueTask.CompletedTask;

            return LoadChunkImpl(y, x, now);
        }

        public async ValueTask LoadChunkImpl(int y, int x, bool now)
        {
            ChunkInstance chunk = new(y, x);
            var tasksource = new TaskCompletionSource();
            chunk.chunkLoading = tasksource.Task;
            chunks.Add(chunk);
            chunksXY[(y, x)] = chunk;

            try
            {
                await LoadChunkBody(chunk, y, x, tasksource);
            }
            catch (Exception e)
            {
                Console.WriteLine($"Exception while loading chunk [{y}, {x}] - tile abandoned");
                Console.WriteLine(e);
            }
            finally
            {
                // chunkLoading MUST complete no matter what: UnloadChunk awaits it unconditionally,
                // so a load that dies (corrupt ADT/BLP, ...) with the task left incomplete wedges
                // unloading and with it the whole world load. Completion happens on the game loop
                // because awaiters resume inline on the completing thread (as on the normal path).
                if (!tasksource.Task.IsCompleted)
                {
                    await engine.EnterGameLoop;
                    tasksource.TrySetResult();
                }
            }
        }

        private async ValueTask LoadChunkBody(ChunkInstance chunk, int y, int x, TaskCompletionSource tasksource)
        {
            var cancelationToken = chunk.loading.Token;

            chunk.groupNode = entityManager.CreateEntity(archetypes.GroupArchetype, $"Chunk[{chunk.X}, {chunk.Z}]");
            entityManager.SetParent(chunk.groupNode, EnsureChunksRoot());

            var WDTflag = worldManager.GetTileFlags(x, y);

            FileId fullName, fullNameTex0, fullNameObj0, fullNameLod;
            chunk.swappedFrom = worldManager.GetSwappedTileDirectory(x, y);
            unsafe
            {
                if (gameContext.CurrentMap == null)
                {
                    throw new Exception();
                }
                string directory = chunk.swappedFrom ?? gameContext.CurrentMap->Directory.ToString();
                fullName = gameFiles.Adt(directory, x, y);
                fullNameTex0 = gameFiles.AdtTex0(directory, x, y);
                fullNameObj0 = gameFiles.AdtObj0(directory, x, y);
                fullNameLod = gameFiles.AdtLod0(directory, x, y);
            }
            var readFile = gameFiles.ReadFile(fullName, true);
            var readTex0 = gameFiles.ReadFile(fullNameTex0, true);
            var readObj0 = gameFiles.ReadFile(fullNameObj0, true);
            var readLod = gameFiles.ReadFile(fullNameLod, true);
            var file = await readFile;
            var fileTex0 = await readTex0;
            var fileObj0 = await readObj0;
            var fileLod = await readLod;
            if (file == null)
            {
                fileTex0?.Dispose();
                fileObj0?.Dispose();
                fileLod?.Dispose();
                // some maps list tiles which the client doesn't have (e.g. Molten Core): said once for a map
                if (missingTilesSaidFor != gameContext.CurrentMapId)
                {
                    missingTilesSaidFor = gameContext.CurrentMapId;
                    Console.WriteLine("File " + fullName + " is listed by its map, but it is not in the client (said once for a map)");
                }
                tasksource.SetResult();
                return;
            }
            if (cancelationToken.IsCancellationRequested)
            {
                file.Dispose();
                fileTex0?.Dispose();
                fileObj0?.Dispose();
                fileLod?.Dispose();
                tasksource.SetResult();
                return;
            }

            // parsing the file and all the work on its content stay off the game thread
            await engine.EnterThreadPool;
            var adt = ParseAdt(fullName, file, fileTex0, fileObj0, fileLod, WDTflag);
            var terrain = PrepareTerrain(adt, chunk);

            await engine.EnterGameLoop;

            if (cancelationToken.IsCancellationRequested)
            {
                terrain.ReturnArrays();
                tasksource.SetResult();
                return;
            }

            CreateTerrainColliders(chunk, terrain);
            await CreateTerrain(chunk, adt, terrain);
            if (adt.HasLiquid)
                CreateWater(chunk, adt);

            if (cancelationToken.IsCancellationRequested)
            {
                tasksource.SetResult();
                return;
            }

            // Retain placements so objects can be spawned later (only in the inner ring; not here).
            chunk.m2Placements = adt.M2Objects;
            chunk.wmoPlacements = adt.WorldMapObjects;

            tasksource.SetResult();
        }

        // All ChunksInBlock sub-chunk splat/holes maps are merged into ONE 2D texture per tile
        // (a 16x16 grid of the per-chunk cells), sampled bindlessly with a sub-UV computed from
        // ChunkId - so terrain has just two ordinary bindless 2D textures per tile instead of a
        // set-1 sampler2DArray. See lit.frag atlasUV(): the chunk-local UV is clamped + half-texel
        // inset so linear filtering never crosses a cell seam (no bleed; matches the old per-layer
        // ClampToEdge exactly).
        private const int SplatCell = 64;
        private const int HolesCell = AdtChunk.HolesInChunk;
        private const int SplatAtlasSize = Constants.ChunksInBlockX * SplatCell; // 1024
        private const int HolesAtlasSize = Constants.ChunksInBlockX * HolesCell; // 128

        /// <summary>What is made of the file of a tile off the game thread; the game thread makes the terrain of it.</summary>
        private sealed class TerrainTileData
        {
            /// <summary>For every vertex: its normal, the color painted on it and its height, the way lit.vert reads them</summary>
            public Vector4[] HeightsNormal = null!;
            public Rgba32[] SplatAtlas = null!;
            public Rgba32[] HolesAtlas = null!;
            public bool HasHoles;
            /// <summary>Vertices of each chunk and the indices which are the same for all of them, both from the array pools</summary>
            public Vector3[][] SubVertices = null!;
            public ushort[] ColliderIndices = null!;
            public float MinHeight, MaxHeight;

            public void ReturnArrays()
            {
                foreach (var vertices in SubVertices)
                    if (vertices != null)
                        ArrayPool<Vector3>.Shared.Return(vertices);
                ArrayPool<ushort>.Shared.Return(ColliderIndices);
                ReturnAtlases();
            }

            /// <summary>Once the maps of the layers and of the holes are textures (or are not going to be).</summary>
            public void ReturnAtlases()
            {
                if (SplatAtlas == null)
                    return;
                ArrayPool<Rgba32>.Shared.Return(SplatAtlas);
                ArrayPool<Rgba32>.Shared.Return(HolesAtlas);
                SplatAtlas = HolesAtlas = null!;
            }
        }

        /// <summary>The position of the corner of a tile from which its chunks go</summary>
        private static Vector3 GetTilePosition(ADT adt) => new(adt.Chunks[0].BasePosition.X, adt.Chunks[0].BasePosition.Y, 0);

        private int missingTilesSaidFor = -1;

        private ADT ParseAdt(FileId name, PooledArray<byte> file, PooledArray<byte>? fileTex0, PooledArray<byte>? fileObj0, PooledArray<byte>? fileLod, WdtFlags? wdtFlags)
        {
            try
            {
                return new ADT(gameFiles.WoWVersion, new MemoryBinaryReader(file),
                    fileTex0 == null ? null : new MemoryBinaryReader(fileTex0),
                    fileObj0 == null ? null : new MemoryBinaryReader(fileObj0),
                    fileLod == null ? null : new MemoryBinaryReader(fileLod), wdtFlags,
                    dbcManager.LiquidObjectStore, dbcManager.LiquidTypeStore, dbcManager.LiquidMaterialStore);
            }
            catch (Exception e)
            {
                Console.WriteLine("Exception while loading ADT " + name);
                Console.WriteLine(e);
                throw;
            }
            finally
            {
                file.Dispose();
                fileTex0?.Dispose();
                fileObj0?.Dispose();
                fileLod?.Dispose();
            }
        }

        /// <summary>Everything about the ground of a tile which doesn't need the game thread: heights, the maps of its
        /// layers and holes, and what the chunk remembers for lookups (heights, areas, what grows where).</summary>
        private static TerrainTileData PrepareTerrain(ADT adt, ChunkInstance chunk)
        {
            chunk.heights = new float[Constants.ChunksInBlockX * 9, Constants.ChunksInBlockY * 9];
            var middleHeights = chunk.middleHeights = new float[ChunkInstance.SquaresInRow * ChunkInstance.SquaresInRow];
            var groundEffects = chunk.groundEffects = new uint[ChunkInstance.SquaresInRow * ChunkInstance.SquaresInRow];
            // from the pool: the map of the layers alone is 4 MB for a tile, and it is garbage as soon as it is a texture
            var splatAtlas = ArrayPool<Rgba32>.Shared.Rent(SplatAtlasSize * SplatAtlasSize);
            var holesAtlas = ArrayPool<Rgba32>.Shared.Rent(HolesAtlasSize * HolesAtlasSize);
            splatAtlas.AsSpan(0, SplatAtlasSize * SplatAtlasSize).Clear();
            holesAtlas.AsSpan(0, HolesAtlasSize * HolesAtlasSize).Clear();
            var heightsNormal = new Vector4[Constants.VerticesInChunk * Constants.ChunksInBlock];

            // All the CPU-heavy prep (vertex grids, per-pixel splat/shadow merge, holes cells)
            // stays on the thread pool - the game loop below only creates meshes/entities/GPU
            // resources. adt.Chunks is indexed directly (ChunkId = i*16+j, the array order); the
            // previous boxed IEnumerable enumerator cost two interface get_Current calls per splat
            // PIXEL (~2M per tile), all on the game thread.
            float minHeight = float.MaxValue;
            float maxHeight = float.MinValue;
            int k = 0;
            var subVertices = new Vector3[Constants.ChunksInBlock][];

            // the collider index pattern addresses the 145-vertex grid - identical for every
            // sub-chunk, so build it once per tile instead of 256 times
            ushort[] colliderIndices = ArrayPool<ushort>.Shared.Rent(4 * 8 * 8 * 4);
            {
                int k__ = 0;
                for (uint cx = 0; cx < 8; cx++)
                {
                    for (uint cy = 0; cy < 8; cy++)
                    {
                        uint tl = cy * 17 + cx;
                        uint tr = tl + 1;
                        uint middle = tl + 9;
                        uint bl = middle + 8;
                        uint br = bl + 1;

                        colliderIndices[k__++] = (ushort)tl;
                        colliderIndices[k__++] = (ushort)middle;
                        colliderIndices[k__++] = (ushort)tr;
                        //
                        colliderIndices[k__++] = (ushort)tl;
                        colliderIndices[k__++] = (ushort)bl;
                        colliderIndices[k__++] = (ushort)middle;
                        //
                        colliderIndices[k__++] = (ushort)tr;
                        colliderIndices[k__++] = (ushort)middle;
                        colliderIndices[k__++] = (ushort)br;
                        //
                        colliderIndices[k__++] = (ushort)middle;
                        colliderIndices[k__++] = (ushort)bl;
                        colliderIndices[k__++] = (ushort)br;
                    }
                }
            }

            for (int i = 0; i < Constants.ChunksInBlockY; ++i)
            {
                for (int j = 0; j < Constants.ChunksInBlockX; ++j)
                {
                    // this chunk's cell in the per-tile atlas. ChunkId = i*16+j (array order),
                    // so the shader's cell = (ChunkId%16, ChunkId/16) = (j, i) - keep these in sync.
                    int splatCellX = j * SplatCell, splatCellY = i * SplatCell;
                    int holesCellX = j * HolesCell, holesCellY = i * HolesCell;

                    var c = adt.Chunks[i * Constants.ChunksInBlockX + j];
                    chunk.areaIds[i, j] = c.AreaId;
                    for (int row = 0; row < 8; ++row)
                    {
                        for (int column = 0; column < 8; ++column)
                        {
                            int square = (i * 8 + row) * ChunkInstance.SquaresInRow + j * 8 + column;
                            middleHeights[square] = c.BasePosition.Z + c.Heights[row * 17 + 9 + column];
                            groundEffects[square] = c.GetGroundEffect(row, column);
                        }
                    }
                    var basePos = c.BasePosition;
                    int k_ = 0;
                    var verts = subVertices[i * Constants.ChunksInBlockX + j] = ArrayPool<Vector3>.Shared.Rent(145);
                    for (int cy = 0; cy < 17; ++cy)
                    {
                        for (int cx = 0; cx < (cy % 2 == 0 ? 9 : 8); cx++)
                        {
                            float VERTX = 0;
                            if (cy % 2 == 0)
                            {
                                VERTX = cx / 8.0f * Constants.ChunkSize;
                            }
                            else
                            {
                                VERTX = (Constants.ChunkSize / 8) * 7 * (cx / 7.0f) + Constants.ChunkSize / 8 / 2;
                            }
                            float VERTY = cy / 16.0f * Constants.ChunkSize;
                            var vert = new Vector3(-VERTY, -VERTX, c.Heights[k_]) + basePos;
                            verts[k_] = vert;

                            if (cy % 2 == 0) // inner row, 8 verts
                            {
                                int yIndex2 = (15 - j) * 9 + 8 - cx;
                                int xIndex2 =  (15 - i) * 9 + 8 - cy/2;
                                chunk.heights[xIndex2, yIndex2] = vert.Z;
                            }
                            vert.Z.MinMax(ref minHeight, ref maxHeight);

                            // the normal points up, so two of its coordinates are enough: the third place is for the color
                            var norm = c.Normals[k_];
                            heightsNormal[k++] = new Vector4(
                                norm.X,
                                norm.Y,
                                PackVertexColor(c.VertexColors, k_),
                                c.Heights[k_] + basePos.Z
                            );
                            k_++;
                        }
                    }

                    // holes cells default to 0 (no hole) since holesAtlas is zero-initialized
                    var holes = c.Holes;
                    if (holes != null)
                    {
                        for (int hx = 0; hx < HolesCell; hx++)
                        {
                            for (int hy = 0; hy < HolesCell; hy++)
                            {
                                holesAtlas[(holesCellX + hx) + (holesCellY + hy) * HolesAtlasSize] =
                                    new Rgba32(holes[hx, hy] ? 255 : 0, 0, 0);
                            }
                        }
                    }

                    var sm = c.SplatMap;
                    var shadowMap = c.ShadowMap;
                    var len = sm?.GetLength(2) ?? 0;
                    for (int _x = 0; _x < 64; ++_x)
                    {
                        for (int _y = 0; _y < 64; ++_y)
                        {
                            var col = new Rgba32(len >= 1 ? sm[_x, _y, 0] : (byte)255,
                                len >= 2 ? sm[_x, _y, 1] : (byte)0,
                                len >= 3 ? sm[_x, _y, 2] : (byte)0,
                                shadowMap != null && shadowMap[_x, _y] ? (byte)255 : (byte)0);
                            var left = 255 - col.B;
                            col.G = (byte)Math.Min(col.G, left);
                            left -= col.G;
                            col.R = (byte)Math.Min(col.R, left);
                            splatAtlas[(splatCellX + _x) + (splatCellY + _y) * SplatAtlasSize] = col;
                        }
                    }
                }
            }

            return new TerrainTileData
            {
                HeightsNormal = heightsNormal,
                SplatAtlas = splatAtlas,
                HolesAtlas = holesAtlas,
                HasHoles = holesAtlas.AsSpan(0, HolesAtlasSize * HolesAtlasSize).ContainsAnyExcept(default(Rgba32), new Rgba32(0, 0, 0)),
                SubVertices = subVertices,
                ColliderIndices = colliderIndices,
                MinHeight = minHeight,
                MaxHeight = maxHeight
            };
        }

        private void CreateTerrainColliders(ChunkInstance chunk, TerrainTileData terrain)
        {
            var subVertices = terrain.SubVertices;
            var colliderIndices = terrain.ColliderIndices;
            // colliders: one managed mesh + entity per sub-chunk (mesh/entity managers are
            // game-thread only)
            for (int idx = 0; idx < Constants.ChunksInBlock; ++idx)
            {
                var verts = subVertices[idx];
                var subChunkMesh = meshManager.CreateManagedOnlyMesh(verts.AsSpan(0, 145), colliderIndices.AsSpan(0, 4 * 8 * 8 * 4));
                ArrayPool<Vector3>.Shared.Return(verts);
                var entity = entityManager.CreateEntity(archetypes.CollisionOnlyArchetype, "Terrain collider"u8);
                entityManager.GetComponent<LegacyCollider>(entity).CollisionMask = Collisions.COLLISION_MASK_TERRAIN;
                entityManager.GetComponent<LocalToWorld>(entity).Matrix = Matrix.Identity;
                var meshRenderer = new MeshRenderer() { Mesh = subChunkMesh, SubMeshId = 0 };
                entityManager.AddArrayComponent(entity, meshRenderer);
                entityManager.GetComponent<WorldMeshBounds>(entity) = (WorldMeshBounds)subChunkMesh.Bounds;
                entityManager.SetParent(entity, chunk.groupNode);
            }
            ArrayPool<ushort>.Shared.Return(colliderIndices);
        }

        /// <summary>The texture with the heights of a texture of the ground: by its number where the client gives it,
        /// by the name of the texture otherwise. Null when it has none.</summary>
        private static FileId? HeightTextureOf(ADT adt, int textureId)
        {
            if (adt.TextureHeights == null || textureId >= adt.TextureHeights.Length)
                return null;
            if (adt.HeightTextures == null)
                return GetHeightTexturePath(adt.Textures[textureId].FileName.ToString());
            if (textureId >= adt.HeightTextures.Length || adt.HeightTextures[textureId].FileType == FileId.Type.FileName)
                return null;
            return adt.HeightTextures[textureId];
        }

        /// <summary>The textures, the material and the entity which draw the ground of a tile.</summary>
        private async ValueTask CreateTerrain(ChunkInstance chunk, ADT adt, TerrainTileData terrain)
        {
            var heightsNormal = terrain.HeightsNormal;
            var splatAtlas = terrain.SplatAtlas;
            var holesAtlas = terrain.HolesAtlas;
            float minHeight = terrain.MinHeight, maxHeight = terrain.MaxHeight;
            var chunkToSplatIdxBindless = new Int4[ChunkToSplatSlotElements];
            int chnk = 0;
            var material = materialManager.CreateMaterial<LitMaterialData_t>(terrain.HasHoles ? pipeline : pipelineWithoutHoles);
            chunk.material = material;
            // material data (incl. the global-buffer slot offsets) is written below, once the slots
            // are allocated and the per-tile heights/splat data has been uploaded.

            var chunkMesh = woWMeshManager.MeshOfChunk;
            var t = new Transform();
            t.Position = GetTilePosition(adt);
            t.Scale = new Vector3(1);
        
            // one merged 2D atlas texture each, sampled bindlessly (indices baked into the material
            // data below).
            // Uploaded in the background: made at once, the frame waits for the GPU to finish with each.
            var splatUpload = textureManager.CreateTextureAsync(new Rgba32[][] { splatAtlas }, SplatAtlasSize, SplatAtlasSize, false, FilteringMode.Linear, WrapMode.ClampToEdge);
            var holesUpload = textureManager.CreateTextureAsync(new Rgba32[][] { holesAtlas }, HolesAtlasSize, HolesAtlasSize, false, FilteringMode.Nearest, WrapMode.ClampToEdge);
            // side by side with the textures of the ground, which the loop below then finds loaded
            var groundTextures = new List<Task<ITexture>>();
            for (int i = 0; i < adt.Textures.Length; ++i)
            {
                groundTextures.Add(woWTextureManager.GetTexture(adt.Textures[i]).AsTask());
                if (HeightTextureOf(adt, i) is { } height)
                    groundTextures.Add(woWTextureManager.GetTexture(height, true).AsTask());
            }
            chunk.splatMapTex = await splatUpload;
            chunk.holesMapTex = await holesUpload;
            terrain.ReturnAtlases();

            // a layer which a chunk doesn't have: with no layers at all (the ground under a dungeon) this is all of it
            int emptyBindlessIndex = textureManager.GetBindlessIndex(woWTextureManager.UntexturedTexture);
            Dictionary<FileId, int> textureToBindlessIndex = new();

            for (int i = 0; i < Constants.ChunksInBlockX; ++i)
            {
                for (int j = 0; j < Constants.ChunksInBlockY; ++j)
                {
                    var colors = new Int4(emptyBindlessIndex);
                    var heights = new Int4(emptyBindlessIndex);
                    // without a height texture all the layers are as high: they just fade one into another
                    var heightScales = Vector4.Zero;
                    var heightOffsets = Vector4.One;
                    var splats = adt.Chunks[chnk].Splats;
                    for (int layer = 0; layer < splats.Length; ++layer)
                    {
                        if (splats[layer].TextureId >= adt.Textures.Length)
                            continue;
                        int textureId = (int)splats[layer].TextureId;
                        var texturePath = adt.Textures[textureId];
                        if (!textureToBindlessIndex.TryGetValue(texturePath, out var slot))
                        {
                            var splatTex = await woWTextureManager.GetTexture(texturePath);
                            slot = textureManager.GetBindlessIndex(splatTex);
                            textureToBindlessIndex[texturePath] = slot;
                            chunk.bindlessSplatTextures.Add(splatTex);
                        }
                        colors[layer] = slot;

                        if (HeightTextureOf(adt, textureId) is not { } heightPath)
                            continue;
                        if (!textureToBindlessIndex.TryGetValue(heightPath, out var heightSlot))
                        {
                            var heightTex = await woWTextureManager.GetTexture(heightPath, true);
                            heightSlot = heightTex == woWTextureManager.EmptyTexture ? -1 : textureManager.GetBindlessIndex(heightTex);
                            textureToBindlessIndex[heightPath] = heightSlot;
                            if (heightSlot != -1)
                                chunk.bindlessSplatTextures.Add(heightTex);
                        }
                        if (heightSlot == -1)
                            continue;
                        heights[layer] = heightSlot;
                        heightScales[layer] = adt.TextureHeights![textureId].Scale;
                        heightOffsets[layer] = adt.TextureHeights[textureId].Offset;
                    }

                    int first = chnk * SplatElementsPerChunk;
                    chunkToSplatIdxBindless[first] = colors;
                    chunkToSplatIdxBindless[first + 1] = heights;
                    chunkToSplatIdxBindless[first + 2] = Unsafe.BitCast<Vector4, Int4>(heightScales);
                    chunkToSplatIdxBindless[first + 3] = Unsafe.BitCast<Vector4, Int4>(heightOffsets);

                    chnk++;
                }
            }
            GC.KeepAlive(groundTextures);

            // Upload this tile's vertex data into shared static set-3 global buffers and bake the slot
            // start offsets into the material (the slot is written before its offset is published).
            chunk.heightsOffset = heightsGlobalBuffer.Allocate();
            heightsGlobalBuffer.Write(chunk.heightsOffset, heightsNormal);
            chunk.splatOffset = chunkToSplatGlobalBuffer.Allocate();
            chunkToSplatGlobalBuffer.Write(chunk.splatOffset, chunkToSplatIdxBindless);

            LitMaterialData_t data = new()
            {
                showGrid = gameProperties.ShowGrid ? 1 : 0,
                heightsOffset = chunk.heightsOffset,
                splatOffset = chunk.splatOffset,
                splatTexIndex = textureManager.GetBindlessIndex(chunk.splatMapTex),
                holesTexIndex = textureManager.GetBindlessIndex(chunk.holesMapTex),
            };
            material.SetMaterialData(ref data);

            //chunk.terrainHandle = renderManager.RegisterDynamicRenderer(chunkMesh.Handle, material, 0, t);
            
            var terrainEntity = entityManager.CreateEntity(archetypes.TerrainEntityArchetype, "Terrain renderer"u8);
            entityManager.GetComponent<LocalToWorld>(terrainEntity).Matrix = t.LocalToWorldMatrix;
            entityManager.AddArrayComponent(terrainEntity, new MeshRenderer() { Mesh = chunkMesh, SubMeshId = 0, Material = material, Opaque = !material.BlendingEnabled });
            var localBounds = new BoundingBox(
                chunkMesh.Bounds.Minimum with { Z = minHeight },
                chunkMesh.Bounds.Maximum with { Z = maxHeight });
            entityManager.GetComponent<WorldMeshBounds>(terrainEntity) = RenderManager.LocalToWorld((MeshBounds)localBounds, new LocalToWorld() { Matrix = t.LocalToWorldMatrix });
            terrainEntity.SetForceDisabledRendering(entityManager, !RenderTerrain);
            chunk.terrainEntity = terrainEntity;
            entityManager.SetParent(terrainEntity, chunk.groupNode);
            chunk.terrainLoaded = true;
        }

        private void CreateWater(ChunkInstance chunk, ADT adt)
        {
            var tilePosition = GetTilePosition(adt);

            chunk.liquids = adt.MH2OLiquidChunks;

            // a tile which is all under one sheet of water, e.g. of the sea: one big square will do
            bool isOneSheet = true;
            float? waterHeight = null;
            for (int i = 0; i < Constants.ChunksInBlock && isOneSheet; ++i)
            {
                var liquidChunk = adt.MH2OLiquidChunks[i];
                if (liquidChunk.LayerCount != 1 ||
                    !liquidChunk.LiquidInstances![0].IsSingleHeight ||
                    woWMeshManager.GetLiquidMaterial(liquidChunk.LiquidInstances[0].LiquidTypeId) != woWMeshManager.WaterMaterial ||
                    (waterHeight.HasValue && Math.Abs(liquidChunk.LiquidInstances[0].MinHeightLevel - waterHeight.Value) > float.Epsilon))
                    isOneSheet = false;
                else
                    waterHeight = liquidChunk.LiquidInstances[0].MinHeightLevel;
            }

            if (isOneSheet)
            {
                var sheet = woWMeshManager.GenerateGiganticWaterMesh(waterHeight!.Value);
                CreateLiquidEntity(chunk, meshManager.CreateMesh(sheet.Item1, sheet.Item2), tilePosition, woWMeshManager.WaterMaterial);
                return;
            }

            // one mesh for each kind of liquid which looks its own way: water, lava, slime...
            var parts = new Dictionary<Material, (List<Vector3[]> Vertices, List<ushort[]> Indices, List<Vector3> Offsets)>();
            for (int chunkY = 0; chunkY < Constants.ChunksInBlockY; ++chunkY)
            {
                for (int chunkX = 0; chunkX < Constants.ChunksInBlockX; ++chunkX)
                {
                    var liquidChunk = adt.MH2OLiquidChunks[chunkY * Constants.ChunksInBlockX + chunkX];
                    if (liquidChunk.LiquidInstances == null)
                        continue;
                    var chunkPosition = new Vector3(tilePosition.X - chunkY * Constants.ChunkSize, tilePosition.Y - chunkX * Constants.ChunkSize, 0);
                    for (var index = 0; index < liquidChunk.LiquidInstances.Length; index++)
                    {
                        var material = woWMeshManager.GetLiquidMaterial(liquidChunk.LiquidInstances[index].LiquidTypeId);
                        if (!parts.TryGetValue(material, out var part))
                            parts[material] = part = (new List<Vector3[]>(), new List<ushort[]>(), new List<Vector3>());
                        var (vertices, indices) = woWMeshManager.GenerateWaterMesh(ref liquidChunk.LiquidInstances[index]);
                        part.Vertices.Add(vertices);
                        part.Indices.Add(indices);
                        part.Offsets.Add(chunkPosition);
                    }
                }
            }

            foreach (var (material, part) in parts)
            {
                var merged = MeshBatcher.MergeMeshes(part.Vertices, part.Indices, part.Offsets);
                CreateLiquidEntity(chunk, meshManager.CreateMesh(merged.Item1, merged.Item2), Vector3.Zero, material);
            }
        }

        private void CreateLiquidEntity(ChunkInstance chunk, IMesh mesh, Vector3 position, Material material)
        {
            var trsMatrix = Utilities.TRS(position, Quaternion.Identity, Vectors.One);
            var entity = entityManager.CreateEntity(archetypes.TerrainEntityArchetype, "Water renderer"u8);
            entityManager.GetComponent<LocalToWorld>(entity).Matrix = trsMatrix;
            entityManager.AddArrayComponent(entity, new MeshRenderer() { Mesh = mesh, SubMeshId = 0, Material = material, Opaque = false });
            // a sheet of liquid has no height of its own
            var localBounds = mesh.Bounds;
            localBounds = localBounds.WithSize(localBounds.Size with { Z = Math.Max(localBounds.Size.Z, 10) });
            entityManager.GetComponent<WorldMeshBounds>(entity) = RenderManager.LocalToWorld((MeshBounds)localBounds, new LocalToWorld() { Matrix = trsMatrix });
            entityManager.SetParent(entity, chunk.groupNode);
            chunk.meshes.Add(mesh);
        }

        private async ValueTask LoadModules(ChunkInstance chunk, CancellationToken cancellationToken)
        {
            ValueTask LoadModuleChunk(IGameModule arg)
            {
                return arg.LoadChunk(gameContext.CurrentMapId, chunk.X, chunk.Z, cancellationToken);
            }

            await moduleManager.ForEach(LoadModuleChunk);
        }

        private async ValueTask LoadObjects(ChunkInstance chunk, CancellationToken cancellationToken)
        {
            // modules belong to the inner ring too; load them first so they're up before the M2/WMO spawns
            if (!chunk.modulesLoaded)
            {
                await LoadModules(chunk, cancellationToken);
                chunk.modulesLoaded = true;
            }

            // side by side: the trees don't wait for the last chair in the last house
            var buildings = chunk.wmoPlacements == null ? Task.CompletedTask : LoadWorldMapObjects(chunk.wmoPlacements, chunk, cancellationToken).AsTask();
            var models = chunk.m2Placements == null ? Task.CompletedTask : LoadM2(chunk.m2Placements, chunk, cancellationToken).AsTask();
            await Task.WhenAll(buildings, models);
        }

        // Safe to call every frame; no-ops until terrain is ready and while an object op is in flight.
        private void EnsureChunkObjects(ChunkInstance chunk)
        {
            if (chunk.objectsLoaded || chunk.objectsBusy || chunk.objectsUnloading || !chunk.terrainLoaded || chunk.loading == null)
                return;
            chunk.objectsBusy = true;
            // linked to chunk.loading so a full unload cancels objects too; cancellable alone for downgrade
            chunk.objectsCts = CancellationTokenSource.CreateLinkedTokenSource(chunk.loading.Token);
            chunk.objectsTask = LoadChunkObjects(chunk).AsTask();
        }

        private async ValueTask LoadChunkObjects(ChunkInstance chunk)
        {
            var token = chunk.objectsCts!.Token;
            try
            {
                if (!token.IsCancellationRequested)
                    await LoadObjects(chunk, token);
                if (!token.IsCancellationRequested)
                    chunk.objectsLoaded = true;
            }
            catch (OperationCanceledException)
            {
                // unloaded meanwhile - not an error
            }
            catch (Exception e)
            {
                // objectsTask must never fault: UnloadChunk/DowngradeChunkObjects await it, and a throw there
                // aborted the whole map load (UnloadAllChunks) - the view hung on "Loading essential things"
                // Marked loaded with what it got so far (released by the downgrade/unload as usual): left not-loaded,
                // EnsureChunkObjects restarted the failing load every frame. It retries once the chunk leaves the
                // objects radius and comes back.
                chunk.objectsLoaded = true;
                Console.WriteLine($"Exception while loading objects of chunk [{chunk.X}, {chunk.Z}] - the rest of its objects skipped");
                Console.WriteLine(e);
            }
            finally
            {
                chunk.objectsBusy = false;
            }
        }

        // Downgrade: drop this chunk's object spawns but keep its terrain (it left the inner ring).
        private void BeginUnloadChunkObjects(ChunkInstance chunk)
        {
            if (chunk.objectsUnloading)
                return;
            chunk.objectsUnloading = true;
            var inFlightLoad = chunk.objectsBusy ? chunk.objectsTask : null;
            chunk.objectsTask = DowngradeChunkObjects(chunk, inFlightLoad).AsTask();
        }

        private async ValueTask DowngradeChunkObjects(ChunkInstance chunk, Task? inFlightLoad)
        {
            try
            {
                chunk.objectsCts?.Cancel();
                if (inFlightLoad != null)
                    await inFlightLoad;

                // before the rest, which takes several frames: by then the tile could be loaded anew, with its modules
                await UnloadChunkModules(chunk);
                await ReleaseChunkObjects(chunk);
                chunk.objectsCts?.Dispose();
                chunk.objectsCts = null;
                chunk.objectsLoaded = false;
            }
            finally
            {
                chunk.objectsUnloading = false;
            }
        }

        /// <summary>Like loading, for a part of each frame only: a district of a city has thousands of objects, and
        /// all of them destroyed at once stopped the frame in which the camera crossed the border of a tile.</summary>
        private async ValueTask ReleaseChunkObjects(ChunkInstance chunk)
        {
            for (int i = 0; i < chunk.mdx.Count; ++i)
            {
                ReleaseM2(chunk.mdx[i]);
                if (ShouldUnloadLater())
                    await engine.NextFrame;
            }
            chunk.mdx.Clear();
            for (int i = 0; i < chunk.wmos.Count; ++i)
            {
                var building = TakeUnusedWmo(chunk.wmos[i]);
                // a city can be one building: what is in it goes first, piece by piece
                while (entityManager.Exist(building) && entityManager.GetComponent<Relationship>(building).FirstChild is var child && child != Entity.Empty)
                {
                    entityManager.DestroyEntity(child);
                    if (ShouldUnloadLater())
                        await engine.NextFrame;
                }
                if (entityManager.Exist(building))
                    entityManager.DestroyEntity(building);
            }
            chunk.wmos.Clear();
        }

        // tiles which are being unloaded, and whether nobody sees that they are (another map is about to be loaded)
        private int chunksUnloading;
        private bool unloadingEverything;

        private bool ShouldUnloadLater() => !unloadingEverything && LoadBudgetExceeded();

        // idempotent via modulesLoaded (called from both downgrade and full unload)
        private async ValueTask UnloadChunkModules(ChunkInstance chunk)
        {
            if (!chunk.modulesLoaded)
                return;
            chunk.modulesLoaded = false;
            await moduleManager.ForEach(arg => arg.UnloadChunk(chunk.X, chunk.Z));
        }

        private Dictionary<M2Id, LoadedM2> loadedM2s = new();

        // of the loads of models and buildings, to tell one load of a placement from a later one of the same
        private int nextLoadId;

        private record struct LoadedM2
        {
            public M2Id Id;
            public int RefCount;
            public Entity Entity;
            public int LoadId;

            public LoadedM2(M2Id id, int refCount)
            {
                Id = id;
                RefCount = refCount;
            }
        }

        // Decrements an M2's refcount, destroying it (and its child lights) at zero. Game-thread only.
        private void ReleaseM2(M2Id id)
        {
            if (!loadedM2s.TryGetValue(id, out var loadedM2))
                return;
            if (loadedM2.RefCount <= 1)
            {
                loadedM2s.Remove(id);
                if (loadedM2.Entity != Entity.Empty)
                    entityManager.DestroyEntity(loadedM2.Entity);
            }
            else
                loadedM2s[id] = loadedM2 with { RefCount = loadedM2.RefCount - 1 };
        }

        private async ValueTask LoadM2(M2PlacementData[] m2Objects, ChunkInstance chunk, CancellationToken cancellationToken)
        {
            // Stage 1: dedup and start every new M2's load concurrently (overlapping their await-chains);
            // the refcount is registered up front so a sibling chunk loading the same placement dedups.
            var pending = new List<(M2PlacementData m2, ValueTask<MdxManager.MdxInstance?> task, int loadId)>(m2Objects.Length);
            foreach (var m2 in m2Objects)
            {
                if (cancellationToken.IsCancellationRequested)
                    break;

                if (loadedM2s.TryGetValue(m2.Id, out var refCount))
                {
                    loadedM2s[m2.Id] = refCount with { RefCount = refCount.RefCount + 1 };
                    chunk.mdx.Add(m2.Id); // record the shared ref, else this chunk never releases it
                    continue;
                }
                int loadId = ++nextLoadId;
                loadedM2s[m2.Id] = new LoadedM2(m2.Id, 1) { LoadId = loadId };
                pending.Add((m2, PrepareM2(m2.M2Path), loadId));
                if (LoadBudgetExceeded())
                    await engine.NextFrame;
            }

            // Stage 2: finalize under the shared budget; roll back the refcount of any entry that never
            // finalizes (cancelled/null/failed) so an aborted load doesn't leak a model.
            // Entries before firstUnowned are recorded in chunk.mdx (released with the chunk) or already released; the
            // rest still hold their stage-1 refcount, which a throw (a broken model) must drop too - else they stay
            // "loaded" without an entity and every later chunk referencing them dedups into an invisible model.
            int firstUnowned = 0;
            try
            {
                // The chunk can be unloaded while its models load. What only it wanted is dropped then. But a
                // neighbour which came later took the same placement as "being loaded" and waits for it: that one
                // is still made, for the neighbour (abandoned = this chunk has no part in it any more). Dropped with
                // the rest, it was a hole in the world for as long as the neighbour stayed.
                bool abandoned = false;
                for (int i = 0; i < pending.Count; i++)
                {
                    var (m2, task, loadId) = pending[i];
                    if (!abandoned && cancellationToken.IsCancellationRequested)
                    {
                        abandoned = true;
                        for (int k = i; k < pending.Count; k++)
                            ReleaseM2(pending[k].m2.Id);
                        firstUnowned = pending.Count;
                    }
                    if (abandoned && !(loadedM2s.TryGetValue(m2.Id, out var wanted) && wanted.LoadId == loadId))
                        continue;

                    var m = await task;
                    if (!abandoned && cancellationToken.IsCancellationRequested)
                    {
                        abandoned = true;
                        for (int k = i; k < pending.Count; k++)
                            ReleaseM2(pending[k].m2.Id);
                        firstUnowned = pending.Count;
                    }
                    // nobody remembers it any more (or it is another load of the same placement)
                    if (!(loadedM2s.TryGetValue(m2.Id, out var mine) && mine.LoadId == loadId))
                    {
                        if (!abandoned)
                            firstUnowned = i + 1;
                        continue;
                    }
                    var t = new Transform();
                    t.Position = new Vector3(32 * Constants.BlockSize - m2.AbsolutePosition.Z, (32 * Constants.BlockSize - m2.AbsolutePosition.X), m2.AbsolutePosition.Y);
                    t.Scale = Vector3.One * m2.Scale;
                    t.Rotation = Utilities.FromEuler(m2.Rotation.X, m2.Rotation.Y + 180,  m2.Rotation.Z);

                    Entity entity;
                    if (m == null)
                    {
                        // nothing to draw, but it can be smoke, mist or falling leaves
                        var effectsModel = await LoadEffectsOnlyModel(m2.M2Path);
                        if (effectsModel == null || !(loadedM2s.TryGetValue(m2.Id, out var after) && after.LoadId == loadId))
                        {
                            if (!abandoned)
                            {
                                ReleaseM2(m2.Id);
                                firstUnowned = i + 1;
                            }
                            continue;
                        }
                        entity = SpawnEffectsOnly(effectsModel, t.LocalToWorldMatrix, m2.Id.ToString(), EnsureM2GroupNode());
                    }
                    else
                        entity = SpawnM2Instance(m, t.LocalToWorldMatrix, m2.Id.ToString(), EnsureM2GroupNode());
                    if (!abandoned)
                    {
                        chunk.mdx.Add(m2.Id);
                        firstUnowned = i + 1;
                    }

                    if (entity != Entity.Empty)
                    {
                        var loadedM2 = loadedM2s[m2.Id];
                        loadedM2.Entity = entity;
                        loadedM2s[m2.Id] = loadedM2;
                    }

                    if (entity != Entity.Empty && m != null)
                    {
                        entityManager.GetComponent<Adt_M2Object>(entity) = new Adt_M2Object()
                        {
                            AbsolutePosition = m2.AbsolutePosition,
                            Rotation = m2.Rotation,
                            Scale = m2.Scale,
                            Flags = m2.Flags,
                            Id = m2.Id
                        };
                    }

                    if (LoadBudgetExceeded())
                        await engine.NextFrame;
                }
            }
            catch
            {
                for (int k = firstUnowned; k < pending.Count; k++)
                    ReleaseM2(pending[k].m2.Id);
                throw;
            }
        }

        // Spawns a single static M2 instance at the given world matrix, parented to `parent`.
        // Handles animation slot allocation, per-material renderers and the model's own lights.
        // Returns Entity.Empty if the model has no materials.
        private Entity SpawnM2Instance(MdxManager.MdxInstance m, in Matrix worldMatrix, string name, Entity parent)
        {
            Entity entity = Entity.Empty;
            int animBoneBase = 0, animColorBase = 0, animTexBase = 0;
            if (m.HasAnimations)
            {
                (animBoneBase, animColorBase, animTexBase) = gameContext.AnimationSystem.AllocateAnimationSlots(m.model);
            }

            bool first = true;

            foreach (var material in m.materials)
            {
                if (first)
                {
                    entity = entityManager.CreateEntity(
                        m.HasAnimations ? archetypes.StaticM2WorldObjectAnimatedArchetype : archetypes.StaticM2WorldObjectArchetype,
                        name);

                    if (m.HasAnimations)
                    {
                        entityManager.SetManagedComponent(entity, new M2AnimationComponentData(m.model)
                        {
                            // a doodad of the ground or of a building: nothing else knows of its ranges, and without
                            // this the buffers of animations grew with every tile which was ever loaded
                            GivesSlotsBackTo = gameContext.AnimationSystem,
                            SetNewAnimation = 0,
                            BoneBase = animBoneBase,
                            ColorBase = animColorBase,
                            TexTransformBase = animTexBase,
                            _boneCache = AnimationSystem.IdentityMatrix(m.model.bones.Length).ToArray(),
                            _colorCache = AnimationSystem.IdentityColors(m.model).ToArray(),
                            _texTransformCache = AnimationSystem.IdentityMatrix(m.model.texture_transforms.Length + 1).ToArray(),
                        });
                    }
                }
                var instanceData = new Int4(
                    material.batch.colorIndex < 0 ? -1 : animColorBase + material.batch.colorIndex,
                    material.batch.textureTransformIndex < 0 ? -1 : animTexBase + material.batch.textureTransformIndex,
                    material.batch.textureTransformIndex2 < 0 ? -1 : animTexBase + material.batch.textureTransformIndex2,
                    animBoneBase);
                renderManager.SetupRendererEntity(entity, m.mesh.Handle, material.material, material.submesh, worldMatrix, instanceData);

                first = false;
            }

            if (entity != Entity.Empty)
            {
                entityManager.SetParent(entity, parent);
                entityManager.SetManagedComponent(entity, new MdxRenderer(m){ Owner = entity });
                AttachEffects(entity, m.model, m.HasAnimations);
                if (m.simplerLooks > 0)
                    entityManager.AddComponent(entity, new ModelDetail { Looks = m.simplerLooks, PartsOfLook = m.partsOfLook });

                if (m.model.lights.Length > 0)
                {
                    int i = 0;
                    entityManager.AddComponent(entity, new DirtyPosition()); // normally it was static M2, but light makes it a parent, so add DirtyPosition
                    foreach (var light in m.model.lights)
                    {
                        var lightEntity = entityManager.CreateEntity(archetypes.M2PointLightsArchetype);

                        entityManager.GetComponent<EntityName>(lightEntity)
                            = $"M2 Light[{name}, {i}]";

                        entityManager.SetParent(lightEntity, entity);

                        entityManager.GetComponent<CopyParentTransform>(lightEntity)
                            .Parent = entity;

                        entityManager.GetComponent<CopyParentTransform>(lightEntity)
                            .Local = Matrix.CreateTranslation(light.position);

                        entityManager.SetManagedComponent(lightEntity, new AnimatedM2Light()
                        {
                            M2 = m.model,
                            M2Light = light
                        });
                        i++;
                    }
                }
            }

            return entity;
        }

        /// <summary>Gives a doodad the particles and ribbons of its model.</summary>
        private void AttachEffects(Entity entity, M2 model, bool animated)
        {
            if (model.particle_emitters.Length == 0 && model.ribbon_emitters.Length == 0)
                return;
            var animation = animated
                ? entityManager.GetManagedComponent<M2AnimationComponentData>(entity)
                : ModelEntitySystem.CreateAnimation(model);
            // a model which is not in the animation system has its bones moved by the effects
            if (gameContext.EffectsManager.Attach(entity, animation) is { } effects)
                effects.ManualAnimation = !animated;
        }

        /// <summary>The model when it has no surfaces but has particles or ribbons, else null.</summary>
        private async ValueTask<M2?> LoadEffectsOnlyModel(FileId path)
        {
            var file = await mdxManager.LoadM2File(path);
            if (file is not var (model, _) || model.particle_emitters.Length == 0 && model.ribbon_emitters.Length == 0)
                return null;
            return model;
        }

        private Entity SpawnEffectsOnly(M2 model, in Matrix worldMatrix, string name, Entity parent)
        {
            var entity = entityManager.CreateEntity(archetypes.EffectSourceArchetype, name);
            entityManager.GetComponent<LocalToWorld>(entity).Matrix = worldMatrix;
            entityManager.SetParent(entity, parent);
            AttachEffects(entity, model, false);
            return entity;
        }

        private Dictionary<WmoId, LoadedWmo> loadedWmos = new();

        private record struct LoadedWmo
        {
            public WmoId Id;
            public int RefCount;
            public Entity Entity;
            public Entity ColliderEntity;
            public int LoadId;

            public LoadedWmo(WmoId id, int refCount)
            {
                Id = id;
                RefCount = refCount;
            }
        }

        // Decrements a WMO's refcount, destroying it (collider + lights cascade) at zero. Game-thread only.
        private void ReleaseWmo(WmoId id)
        {
            var entity = TakeUnusedWmo(id);
            if (entity != Entity.Empty)
                entityManager.DestroyEntity(entity);
        }

        /// <summary>One tile less needs the building. When it was the last one, the building is forgotten here and its
        /// entity is the caller's to destroy.</summary>
        private Entity TakeUnusedWmo(WmoId id)
        {
            if (!loadedWmos.TryGetValue(id, out var loadedWmo))
                return Entity.Empty;
            if (loadedWmo.RefCount <= 1)
            {
                loadedWmos.Remove(id);
                return loadedWmo.Entity;
            }
            loadedWmos[id] = loadedWmo with { RefCount = loadedWmo.RefCount - 1 };
            return Entity.Empty;
        }

        private async ValueTask LoadWorldMapObjects(WorldMapObjectPlacementData[] wmoObjects, ChunkInstance chunk,
            CancellationToken cancellationToken)
        {
            // Stage 1: dedup and start every new WMO's load concurrently (see LoadM2 for the pattern).
            var pending = new List<(WorldMapObjectPlacementData wmoRef, Matrix transform, ValueTask<WmoManager.WmoInstance?> task, int loadId)>(wmoObjects.Length);
            foreach (var wmoReference in wmoObjects)
            {
                if (cancellationToken.IsCancellationRequested)
                    break;

                if (loadedWmos.TryGetValue(wmoReference.Id, out var loadedWmo))
                {
                    loadedWmos[wmoReference.Id] = loadedWmo with { RefCount = loadedWmo.RefCount + 1 };
                    chunk.wmos.Add(wmoReference.Id); // record the shared ref, else this chunk never releases it
                    continue;
                }

                int loadId = ++nextLoadId;
                loadedWmos[wmoReference.Id] = new LoadedWmo(wmoReference.Id, 1) { LoadId = loadId };

                var wmoTransform = new Transform();
                wmoTransform.Position = new Vector3((32 * Constants.BlockSize - wmoReference.AbsolutePosition.Z), (32 * Constants.BlockSize - wmoReference.AbsolutePosition.X), wmoReference.AbsolutePosition.Y);
                wmoTransform.Rotation = Utilities.FromEuler(wmoReference.Rotation.X,  wmoReference.Rotation.Y + 180, wmoReference.Rotation.Z);
                pending.Add((wmoReference, wmoTransform.LocalToWorldMatrix, PrepareWmo(wmoReference.WmoPath), loadId));
                if (LoadBudgetExceeded())
                    await engine.NextFrame;
            }

            // Stage 2: finalize each prepared WMO on the render thread under the shared per-frame budget.
            // see LoadM2: drop the stage-1 refcount of entries not yet recorded in chunk.wmos if anything throws
            int firstUnowned = 0;
            var made = new List<(Entity entity, WmoManager.WmoInstance building, Matrix matrix, string name)>(pending.Count);
            var doodads = new List<Task>(pending.Count);
            try
            {
                // as in LoadM2: a building which a neighbour waits for is made also when this chunk is gone
                bool abandoned = false;
                for (int p = 0; p < pending.Count; p++)
                {
                    var (wmoReference, wmoMatrix, task, loadId) = pending[p];
                    if (!abandoned && cancellationToken.IsCancellationRequested)
                    {
                        abandoned = true;
                        for (int k = p; k < pending.Count; k++)
                            ReleaseWmo(pending[k].wmoRef.Id);
                        firstUnowned = pending.Count;
                    }
                    if (abandoned && !(loadedWmos.TryGetValue(wmoReference.Id, out var wanted) && wanted.LoadId == loadId))
                        continue;

                    var wmoInstance = await task;
                    if (!abandoned && cancellationToken.IsCancellationRequested)
                    {
                        abandoned = true;
                        for (int k = p; k < pending.Count; k++)
                            ReleaseWmo(pending[k].wmoRef.Id);
                        firstUnowned = pending.Count;
                    }
                    // nothing remembers the building any more (e.g. another map was opened), or it is another load
                    // of the same placement: nothing would ever destroy what was made now
                    if (!(loadedWmos.TryGetValue(wmoReference.Id, out var mine) && mine.LoadId == loadId))
                    {
                        if (!abandoned)
                            firstUnowned = p + 1;
                        continue;
                    }
                    if (wmoInstance == null)
                    {
                        if (!abandoned)
                        {
                            ReleaseWmo(wmoReference.Id);
                            firstUnowned = p + 1;
                        }
                        continue;
                    }

                    if (!abandoned)
                    {
                        chunk.wmos.Add(wmoReference.Id);
                        firstUnowned = p + 1;
                    }
                    var (entity, entityCollider) = SpawnWorldMapObject(wmoInstance, in wmoMatrix, wmoReference.Id.ToString(), EnsureWmoGroupNode());

                    // re-read: a sibling chunk may have incremented the refcount since stage 1
                    loadedWmos[wmoReference.Id] = loadedWmos[wmoReference.Id] with { Entity = entity, ColliderEntity = entityCollider };
                    made.Add((entity, wmoInstance, wmoMatrix, wmoReference.Id.ToString()));

                    if (LoadBudgetExceeded())
                        await engine.NextFrame;

                    // parented to the WMO entity so they cascade-destroy; no refcount
                    doodads.Add(LoadWorldMapObjectDoodads(wmoInstance, wmoReference.DoodadSet, wmoReference.Id.ToString(), entity, wmoMatrix,
                        abandoned ? CancellationToken.None : cancellationToken).AsTask()); // (it stops by itself when the building is destroyed)
                }
            }
            catch
            {
                for (int k = firstUnowned; k < pending.Count; k++)
                    ReleaseWmo(pending[k].wmoRef.Id);
                throw;
            }

            await Task.WhenAll(doodads);

            // only after everything is there to be seen: these make it faster to draw, nothing else
            foreach (var (entity, building, matrix, name) in made)
            {
                if (cancellationToken.IsCancellationRequested)
                    return;
                if (!entityManager.Exist(entity))
                    continue;
                await AddSimplerLooks(entity, building, matrix, name);
            }
        }

        /// <summary>The simpler looks of a building are entities under it, of which one or the building itself is seen
        /// (see <see cref="BuildingDetailSystem"/>)</summary>
        private async ValueTask AddSimplerLooks(Entity entity, WmoManager.WmoInstance building, Matrix matrix, string name)
        {
            await wmoManager.LoadSimplerLooks(building);
            if (building.simplerLooks is not { Count: > 0 } looks || !entityManager.Exist(entity))
                return;

            var localToWorld = new LocalToWorld() { Matrix = matrix };
            var bounds = new BoundingBox(new Vector3(float.MaxValue), new Vector3(float.MinValue));
            foreach (var (mesh, _) in building.meshes)
                bounds = BoundingBox.Merge(bounds, RenderManager.LocalToWorld(new MeshBounds() { box = mesh.Bounds }, in localToWorld).box);

            for (int i = 0; i < looks.Count; ++i)
            {
                var look = entityManager.CreateEntity(archetypes.WorldObjectMeshRendererArchetype, $"{name} from afar {i + 1}");
                entityManager.GetComponent<LocalToWorld>(look) = localToWorld;
                entityManager.SetParent(look, entity);
                foreach (var (mesh, materials) in looks[i])
                    for (int j = 0; j < materials.Length; ++j)
                        look.SetRenderer(entityManager, mesh, j, materials[j]);
                look.SetForceDisabledRendering(entityManager, true); // until it is known from where it is looked at
                entityManager.AddComponent(look, BuildingDetail.Of(in bounds, i + 1, looks.Count));
            }
            entityManager.AddComponent(entity, BuildingDetail.Of(in bounds, 0, looks.Count));

            if (LoadBudgetExceeded())
                await engine.NextFrame;
        }

        /// <summary>The entities of a building: the one which draws it, with its lights (and later its doodads) under it,
        /// and the one which things collide with.</summary>
        public (Entity Entity, Entity Collider) SpawnWorldMapObject(WmoManager.WmoInstance wmoInstance, in Matrix wmoMatrix, string name, Entity parent)
        {
            Entity entityCollider = entityManager.CreateEntity(archetypes.CollisionOnlyArchetype, $"{name} collider");
            var entity = entityManager.CreateEntity(archetypes.WorldObjectMeshRendererArchetype, name);

            engine.EntityManager.GetComponent<LocalToWorld>(entity) = new LocalToWorld() { Matrix = wmoMatrix };
            entityManager.GetComponent<LocalToWorld>(entityCollider).Matrix = wmoMatrix;
            entityManager.GetComponent<LegacyCollider>(entityCollider).CollisionMask = Collisions.COLLISION_MASK_WMO;

            entityManager.SetParent(entity, parent);
            entityManager.SetParent(entityCollider, entity);

            if (wmoInstance.wmoData.Lights != null)
            {
                var lights = wmoInstance.wmoData.Lights;
                int i = 0;
                foreach (var light in lights)
                {
                    var lightEntity = entityManager.CreateEntity(archetypes.PointLightsArchetype);

                    entityManager.GetComponent<EntityName>(lightEntity)
                        = $"WMO Light[{name}, {i}]";

                    entityManager.SetParent(lightEntity, entity);

                    ref var lightData = ref entityManager.GetComponent<Light>(lightEntity);
                    lightData.Type = LightType.Point;
                    lightData.AttenuationStart = light.attenStart;
                    lightData.AttenuationEnd = light.attenEnd;
                    lightData.Intensity = light.intensity;
                    lightData.Color = new Vector4(light.color.r / 255.0f, light.color.g / 255.0f, light.color.b / 255.0f, light.color.a / 255.0f);

                    entityManager.GetComponent<LocalToWorld>(lightEntity)
                        .Matrix = Matrix.CreateTranslation(light.position) * wmoMatrix;
                    i++;
                }
            }

            foreach (var mesh in wmoInstance.Meshes)
            {
                int i = 0;
                foreach (var material in mesh.Item2)
                {
                    entity.SetRenderer(entityManager, mesh.Item1, i++, material);

                    if (!material.BlendingEnabled)
                    {
                        entityCollider.SetRenderer(entityManager, mesh.Item1, i - 1, null);
                    }
                }
            }

            return (entity, entityCollider);
        }

        /// <summary>The doodads of a building: its first set and the one which was chosen where it was placed.
        /// They are destroyed together with the building.</summary>
        public ValueTask LoadWorldMapObjectDoodads(WmoManager.WmoInstance wmoInstance, int doodadSet, string name,
            Entity wmoEntity, Matrix wmoMatrix, CancellationToken cancellationToken)
        {
            return dontLoadDoodads ? ValueTask.CompletedTask : LoadWmoDoodads(wmoInstance, doodadSet, name, wmoEntity, wmoMatrix, cancellationToken);
        }

        private async ValueTask LoadWmoDoodads(WmoManager.WmoInstance wmoInstance, int doodadSet, string name,
            Entity wmoEntity, Matrix wmoMatrix, CancellationToken cancellationToken)
        {
            var doodads = wmoInstance.wmoData.DoodadsDefinition;
            if (doodads == null || doodads.Length == 0)
                return;

            // Prepare all doodad meshes concurrently, then finalize under the shared frame budget.
            var pending = new List<(uint d, ValueTask<MdxManager.MdxInstance?> task)>();
            var sets = wmoInstance.wmoData.DoodadSets;
            if (sets == null || sets.Length == 0)
                await AddDoodads(0, (uint)doodads.Length);
            else
            {
                // every building has its first set, and the one which was chosen where it was placed
                await AddDoodads(sets[0].FirstInstanceIndex, sets[0].Count);
                if (doodadSet > 0 && doodadSet < sets.Length)
                    await AddDoodads(sets[doodadSet].FirstInstanceIndex, sets[doodadSet].Count);
            }
            if (cancellationToken.IsCancellationRequested)
                return;

            async ValueTask AddDoodads(uint first, uint count)
            {
                uint end = Math.Min(first + count, (uint)doodads.Length);
                for (uint d = first; d < end && !cancellationToken.IsCancellationRequested; ++d)
                {
                    pending.Add((d, PrepareM2(doodads[d].M2Path)));
                    if (LoadBudgetExceeded())
                        await engine.NextFrame;
                }
            }

            foreach (var (d, task) in pending)
            {
                if (cancellationToken.IsCancellationRequested)
                    return;

                var doodadMesh = await task;
                var effectsModel = doodadMesh == null ? await LoadEffectsOnlyModel(doodads[d].M2Path) : null;
                if (doodadMesh == null && effectsModel == null)
                    continue;
                if (cancellationToken.IsCancellationRequested || !entityManager.Exist(wmoEntity))
                    return;

                var doodad = doodads[d];
                var doodadWorld = Matrix.CreateScale(doodad.Scale)
                    * Matrix.CreateFromQuaternion(doodad.Rotation)
                    * Matrix.CreateTranslation(doodad.Position) * wmoMatrix;

                if (doodadMesh != null)
                    SpawnM2Instance(doodadMesh, doodadWorld, $"{name} doodad {d}", wmoEntity);
                else
                    SpawnEffectsOnly(effectsModel!, doodadWorld, $"{name} doodad {d}", wmoEntity);

                if (LoadBudgetExceeded())
                    await engine.NextFrame;
            }
        }

        public void Dispose()
        {
            foreach (var c in chunks)
                c.Dispose(textureManager, heightsGlobalBuffer, chunkToSplatGlobalBuffer);
        }

        public void Update(float delta)
        {
            if (loadingManager.Value.EssentialLoadingInProgress)
                return;

            if (!gameProperties.LoadWorld)
                return;

            RenderGrid = gameProperties.ShowGrid;

            if (terrainSwapsSeen != worldManager.TerrainSwapsVersion)
            {
                terrainSwapsSeen = worldManager.TerrainSwapsVersion;
                UnloadSwappedChunks();
            }

            (int x, int y) cam = cameraManager.CurrentChunk;
            for (int i = -TerrainLoadRadius; i <= TerrainLoadRadius; ++i)
            {
                for (int j = -TerrainLoadRadius; j <= TerrainLoadRadius; ++j)
                {
                    int cy = cam.x + i;
                    int cx = cam.y + j;
                    LoadChunk(cy, cx, false).FireAndForget();

                    if (Math.Abs(i) <= ObjectsLoadRadius && Math.Abs(j) <= ObjectsLoadRadius
                        && chunksXY.TryGetValue((cy, cx), out var inner))
                        EnsureChunkObjects(inner);
                }
            }

            UnloadChunks();
        }

        private int terrainSwapsSeen;

        // the tiles which now come from another map than the one they were read from go away: they are asked
        // for again as any tile which is not there
        private void UnloadSwappedChunks()
        {
            for (var index = chunks.Count - 1; index >= 0; index--)
            {
                var c = chunks[index];
                if (c.swappedFrom == worldManager.GetSwappedTileDirectory(c.Z, c.X))
                    continue;
                chunksXY.Remove((c.X, c.Z));
                loadedChunks.Remove((c.X, c.Z));
                chunks.RemoveAt(index);
                UnloadChunk(c).FireAndForget();
            }
        }

        private void UnloadChunks()
        {
            (int x, int y) cam = cameraManager.CurrentChunk;
            bool unloadedAny = false;
            for (var index = chunks.Count - 1; index >= 0; index--)
            {
                // a row of tiles is left behind at once: those for which there is no time now go in the next frames
                if (unloadedAny && LoadBudgetExceeded())
                    return;
                var c = chunks[index];
                int cheb = Math.Max(Math.Abs(c.X - cam.x), Math.Abs(c.Z - cam.y));
                if (cheb > TerrainLoadRadius)
                {
                    chunksXY.Remove((c.X, c.Z));
                    loadedChunks.Remove((c.X, c.Z));
                    chunks.Remove(c);
                    unloadedAny = true;
                    UnloadChunk(c).FireAndForget();
                }
                else if (cheb > ObjectsLoadRadius && (c.objectsLoaded || c.objectsBusy) && !c.objectsUnloading)
                {
                    unloadedAny = true;
                    BeginUnloadChunkObjects(c);
                }
            }
        }

        /// <summary>Its terrain is about to be destroyed</summary>
        public event Action<ChunkInstance>? ChunkUnloading;

        private async ValueTask UnloadChunk(ChunkInstance chunk)
        {
            chunksUnloading++;
            try
            {
                await UnloadChunkImpl(chunk);
            }
            finally
            {
                chunksUnloading--;
            }
        }

        private async ValueTask UnloadChunkImpl(ChunkInstance chunk)
        {
            ChunkUnloading?.Invoke(chunk);
            // also cancels the linked objectsCts; await both so nothing finalizes after teardown
            chunk.loading?.Cancel();
            if (chunk.chunkLoading != null)
                await chunk.chunkLoading;
            if (chunk.objectsTask != null)
                await chunk.objectsTask;

            await UnloadChunkModules(chunk);

            chunk.terrainEntity = Entity.Empty;
            // terrain/water renderers and terrain colliders are all parented to chunk.groupNode, so this cascades and destroys them too
            entityManager.DestroyEntity(chunk.groupNode);
            foreach (var obj in chunk.meshes)
                meshManager.DisposeMesh(obj);
            await ReleaseChunkObjects(chunk);

            chunk.objectsCts?.Dispose();
            chunk.objectsCts = null;
            chunk.loading?.Dispose();
            chunk.loading = null;
            chunk.Dispose(textureManager, heightsGlobalBuffer, chunkToSplatGlobalBuffer);
        }

        public async ValueTask UnloadAllChunks()
        {
            var chunksCopy = chunks.ToList();
            chunks.Clear();
            loadedChunks.Clear();
            chunksXY.Clear();
            unloadingEverything = true;
            try
            {
                await Task.WhenAll(chunksCopy.Select(x => UnloadChunk(x).AsTask()).ToList());
                // those which the camera had left before that
                while (chunksUnloading > 0)
                    await engine.NextFrame;
            }
            finally
            {
                unloadingEverything = false;
            }

            // with every chunk gone, every refcount must be back to zero; anything left is a leak
            if (loadedM2s.Count > 0 || loadedWmos.Count > 0)
            {
                Console.WriteLine($"[ChunkManager] refcount leak: {loadedM2s.Count} M2s, {loadedWmos.Count} WMOs still loaded after unloading all chunks, destroying them");
                foreach (var leaked in loadedM2s.Values)
                {
                    if (leaked.Entity != Entity.Empty)
                        entityManager.DestroyEntity(leaked.Entity);
                }
                loadedM2s.Clear();
                foreach (var leaked in loadedWmos.Values)
                {
                    if (leaked.Entity != Entity.Empty)
                        entityManager.DestroyEntity(leaked.Entity);
                }
                loadedWmos.Clear();
            }
        }

        public bool IsLoaded(int y, int x)
        {
            return loadedChunks.Contains((y, x));
        }

        public ChunkInstance? GetLoadedTerrain(int x, int z)
        {
            return chunksXY.TryGetValue((x, z), out var chunk) && chunk.terrainLoaded ? chunk : null;
        }

        public bool IsTerrainLoaded(int y, int x)
        {
            return chunksXY.TryGetValue((y, x), out var chunk) && chunk.terrainLoaded;
        }
    }
}
