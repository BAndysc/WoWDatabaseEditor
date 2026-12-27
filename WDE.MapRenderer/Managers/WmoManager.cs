using System.Collections;
using System.Runtime.InteropServices;
using TheEngine;
using TheEngine.Data;
using TheEngine.Entities;
using TheEngine.Handles;
using TheEngine.Interfaces;
using TheEngine.Resources;
using Veldrid;
using WDE.MpqReader.Readers;
using WDE.MpqReader.Structures;
using WDE.Common.MPQ;
using Pipeline = TheEngine.Resources.Pipeline;

namespace WDE.MapRenderer.Managers
{
    public class WmoManager : System.IDisposable
    {
        private readonly IGameFiles gameFiles;
        private readonly IMeshManager meshManager;
        private readonly WoWTextureManager textureManager;
        private readonly IMaterialManager materialManager;
        private readonly WoWMeshManager woWMeshManager;
        private readonly IPipelineManager pipelineManager;
        private readonly Engine engine;

        [StructLayout(LayoutKind.Sequential, Pack = 4)]
        public struct WmoMaterialData
        {
            public float alphaTest;
            public int layer_mask;
            public int shader_id;
            public int unlit;
            public int brightAtNight;
            public int interior;
            public int translucent;
            public BindlessTextureId texture1Index;
            public BindlessTextureId texture2Index;
            public BindlessTextureId texture3Index;
            public int vertex_shader;
            public int one_layer;
            public BindlessTextureId texture4Index;
            public BindlessTextureId height1Index;
            public BindlessTextureId height2Index;
            public BindlessTextureId height3Index;
            public BindlessTextureId height4Index;
            public BindlessTextureId reflectionIndex;
            public int more_uv;
            public int wmo_pad;
        };

        public class WmoInstance
        {
            public List<(IMesh, Material[])> meshes = new();

            public IEnumerable<(IMesh, Material[])> Meshes => meshes;

            public WMO wmoData;

            /// <summary>The simpler looks of the building, for when it is seen from further and further away
            /// (see <see cref="LoadSimplerLooks"/>); each has all of the building. Null until they are loaded.</summary>
            public List<List<(IMesh, Material[])>>? simplerLooks;

            internal Task? loadingSimplerLooks;

            /// <summary>The water: the simpler looks have none in their files</summary>
            internal readonly List<(IMesh, Material[])> water = new();

            public WmoInstance()
            {
            }

            public void Dispose(IMeshManager meshManager)
            {
                foreach (var mesh in meshes)
                {
                    meshManager.DisposeMesh(mesh.Item1);
                }

                meshes.Clear();
                water.Clear(); // (they were among the meshes)

                if (simplerLooks != null)
                {
                    foreach (var look in simplerLooks)
                        foreach (var mesh in look)
                            meshManager.DisposeMesh(mesh.Item1);
                    simplerLooks = null;
                }
            }
        }

        private readonly LoadBudget loadBudget;
        private Dictionary<FileId, WeakReference<WmoInstance>?> meshes = new();
        private Dictionary<FileId, Task<WmoInstance?>> meshesCurrentlyLoaded = new();

        private Dictionary<(GxBlendMode mode, bool unculled), Pipeline> pipelines = new Dictionary<(GxBlendMode mode, bool unculled), Pipeline>();

        private ShaderHandle wmoShader;

        public WmoManager(IGameFiles gameFiles,
            IMeshManager meshManager,
            WoWTextureManager textureManager,
            IMaterialManager materialManager,
            WoWMeshManager woWMeshManager,
            IShaderManager shaderManager,
            IPipelineManager pipelineManager,
            LoadBudget loadBudget,
            Engine engine)
        {
            this.loadBudget = loadBudget;
            this.gameFiles = gameFiles;
            this.meshManager = meshManager;
            this.textureManager = textureManager;
            this.materialManager = materialManager;
            this.woWMeshManager = woWMeshManager;
            this.pipelineManager = pipelineManager;
            this.engine = engine;

            wmoShader = shaderManager.LoadShader("data/wmo.json");

            Span<bool> trueFalse = stackalloc bool[2];
            trueFalse[0] = false;
            trueFalse[1] = true;
            foreach (var blendMode in Enum.GetValues<GxBlendMode>())
                foreach (bool unculled in trueFalse)
                    CreatePipeline(blendMode, unculled);
        }

        private void CreatePipeline(GxBlendMode blendMode, bool unculled)
        {
            var blending = new BlendAttachmentDescription();
            if (blendMode == GxBlendMode.GxBlend_Opaque)
            {
                //alphaTest = -1.0f;
                blending.BlendEnabled = false;
            }
            else if (blendMode == GxBlendMode.GxBlend_AlphaKey)
            {
                blending.BlendEnabled = false;
                //alphaTest = 0.878431372f; // 224/255
            }
            else if (blendMode == GxBlendMode.GxBlend_Alpha)
            {
                blending.BlendEnabled = true;
                blending.SourceColorFactor = BlendFactor.SourceAlpha;
                blending.DestinationColorFactor = BlendFactor.InverseSourceAlpha;
            }
            else if (blendMode == GxBlendMode.GxBlend_Add)
            {
                blending.BlendEnabled= true;
                blending.SourceColorFactor = BlendFactor.SourceAlpha;
                blending.DestinationColorFactor = BlendFactor.One;
            }
            else if (blendMode == GxBlendMode.GxBlend_Mod)
            {
                blending.BlendEnabled = true;
                blending.SourceColorFactor = BlendFactor.DestinationColor;
                blending.DestinationColorFactor = BlendFactor.Zero;
            }
            else if (blendMode == GxBlendMode.GxBlend_Mod2x)
            {
                blending.BlendEnabled = true;
                blending.SourceColorFactor = BlendFactor.DestinationColor;
                blending.DestinationColorFactor = BlendFactor.SourceColor;
            }
            else if (blendMode == GxBlendMode.GxBlend_ModAdd)
            {
                blending.BlendEnabled = true;
                blending.SourceColorFactor = BlendFactor.DestinationColor;
                blending.DestinationColorFactor = BlendFactor.One;
            }
            else
            {
                //alphaTest = -1.0f;
                blending.BlendEnabled = false;
                //mat.SetUniform("notSupported", 1);
            }

            // the alpha channel blends with the same factors as color (like the old glBlendFunc
            // did for both channels), see the same logic in MdxManager
            blending.SourceAlphaFactor = blending.SourceColorFactor;
            blending.DestinationAlphaFactor = blending.DestinationColorFactor;

            pipelines[(blendMode, unculled)] = pipelineManager.CreatePipeline(wmoShader, PrimitiveTopology.TriangleList, new GraphicsPipelineDescription()
            {
                DepthStencilState = DepthStencilStateDescription.DepthOnlyLessEqual with {DepthWriteEnabled = !blending.BlendEnabled },
                RasterizerState = new RasterizerStateDescription()
                {
                    CullMode = unculled ? FaceCullMode.None : FaceCullMode.Front,
                    FillMode = PolygonFillMode.Solid,
                    FrontFace = FrontFace.Clockwise,
                    DepthClipEnabled = true,
                    ScissorTestEnabled = false,
                },
                BlendState = new BlendStateDescription()
                {
                    AttachmentStates = new BlendAttachmentDescription[]
                    {
                        blending
                    }
                }
            }, false);
            // (these have no alpha test, see CreateMaterial)
            pipelines[(blendMode, unculled)].Solid = blendMode == GxBlendMode.GxBlend_Opaque;
        }

        private Pipeline GetPipeline(GxBlendMode blendMode, bool unculled)
        {
            if (pipelines.TryGetValue((blendMode, unculled), out var pipeline))
                return pipeline;

            throw new Exception($"Pipeline for {blendMode}, {unculled} not found");
        }

        public async ValueTask<WmoInstance?> LoadWorldMapObject(FileId path)
        {
            if (meshes.TryGetValue(path, out var mesh))
            {
                if (mesh.TryGetTarget(out var target))
                    return target;
                meshes.Remove(path);
            }

            if (meshesCurrentlyLoaded.TryGetValue(path, out var loadInProgress))
            {
                return await loadInProgress;
            }

            var completion = new TaskCompletionSource<WmoInstance?>();
            meshesCurrentlyLoaded[path] = completion.Task;
            using var guard = new LoadInProgress<FileId, WmoInstance>(meshesCurrentlyLoaded, path, completion);

            var bytes = await gameFiles.ReadFile(path);
            if (bytes == null)
            {
                meshes[path] = null;
                meshesCurrentlyLoaded.Remove(path);
                completion.SetResult(null);
                return null;
            }

            WMO wmo;
            try
            {
                await engine.EnterThreadPool;
                wmo = WMO.Read(new MemoryBinaryReader(bytes), gameFiles.WoWVersion);
            }
            finally
            {
                bytes.Dispose();
                await engine.EnterGameLoop;
            }

            var groups = await LoadGroups(wmo, path, 0);

            var wmoInstance = new WmoInstance()
            {
                wmoData = wmo
            };

            await MakeMeshes(wmo, groups, wmoInstance.meshes, wmoInstance.water);

            meshes.Add(path, new WeakReference<WmoInstance>(wmoInstance));
            completion.SetResult(wmoInstance);
            meshesCurrentlyLoaded.Remove(path);
            return wmoInstance;
        }

        /// <summary>Loads the simpler looks of a building, if it has any: they come after the building itself, which can
        /// be seen without them.</summary>
        public Task LoadSimplerLooks(WmoInstance building) => building.loadingSimplerLooks ??= LoadSimplerLooksOnce(building);

        private async Task LoadSimplerLooksOnce(WmoInstance building)
        {
            var wmo = building.wmoData;
            var looks = new List<List<(IMesh, Material[])>>();
            try
            {
                for (int level = 1; level < (wmo.GroupFileDataIdsPerLods?.GetLength(0) ?? 1); ++level)
                {
                    var look = new List<(IMesh, Material[])>();
                    await MakeMeshes(wmo, await LoadGroups(wmo, default, level), look, null);
                    if (look.Count == 0)
                        break;
                    look.AddRange(building.water);
                    looks.Add(look);
                }
            }
            catch (Exception e)
            {
                // the building is then drawn in full, or by the looks which could be read
                await engine.EnterGameLoop; // the throw may have happened on the thread pool
                Console.WriteLine("Cannot load the simpler looks of a building: " + e);
            }
            building.simplerLooks = looks;
        }

        private async ValueTask<List<WorldMapObjectGroup>> LoadGroups(WMO wmo, FileId path, int level)
        {
            // side by side: a city is a building of hundreds of groups
            var loads = new List<Task<WorldMapObjectGroup?>>();
            for (int i = 0; i < wmo.Header.nGroups; ++i)
            {
                FileId groupFile;
                if (wmo.GroupFileDataIdsPerLods != null)
                    groupFile = wmo.GroupFileDataIdsPerLods[level, i];
                else
                    groupFile = path.Replace(".wmo", "_" + i.ToString().PadLeft(3, '0') + ".wmo", StringComparison.OrdinalIgnoreCase);
                
                // (a building seen from afar has no groups which are only inside of it)
                if (groupFile.FileType == FileId.Type.FileId && groupFile.FileDataId == 0)
                    continue;

                loads.Add(LoadGroup(wmo, groupFile));
            }

            List<WorldMapObjectGroup> groups = new(loads.Count);
            try
            {
                foreach (var load in loads)
                {
                    var group = await load.ConfigureAwait(false);
                    // bazaarfacade03 and cathy_facade01 - LODs for stormwind used by portal culling,
                    // but gives poor results without portal culling
                    if (group == null || group.Header.uniqueID is 2625 or 2624)
                        continue;
                    groups.Add(group);
                }
            }
            finally
            {
                await engine.EnterGameLoop;
            }
            return groups;
        }

        /// <summary>Ends on a thread of the pool</summary>
        private async Task<WorldMapObjectGroup?> LoadGroup(WMO wmo, FileId file)
        {
            using var bytes = await gameFiles.ReadFileInBackground(file).ConfigureAwait(false);
            if (bytes == null)
                return null;
            await engine.EnterThreadPool;
            return new WorldMapObjectGroup(new MemoryBinaryReader(bytes), in wmo.Header);
        }

        /// <summary>Starts to load all the textures of the groups, side by side.</summary>
        private List<Task<ITexture>> LoadTextures(WMO wmo, List<WorldMapObjectGroup> groups)
        {
            var loads = new List<Task<ITexture>>();
            var seen = new HashSet<int>();
            foreach (var group in groups)
            {
                if (group.Batches == null)
                    continue;
                foreach (var batch in group.Batches)
                {
                    if (!seen.Add(batch.material_id))
                        continue;
                    ref readonly var material = ref wmo.Materials[batch.material_id];
                    var shader = WmoShaders.GetPixelShader(material.shader);
                    Load(material.texture1Name);
                    Load(material.texture2Name);
                    if (WmoShaders.UsesThirdTexture((int)shader))
                        Load(material.texture3Name);
                    if (shader != WmoPixelShader.Layers)
                        continue;
                    Load(material.texture4Name);
                    Load(material.reflectionName);
                    LoadHeight(material.layerHeights.First);
                    LoadHeight(material.layerHeights.Second);
                    LoadHeight(material.layerHeights.Third);
                    LoadHeight(material.layerHeights.Fourth);
                }
            }
            return loads;

            void LoadHeight(uint file)
            {
                if (file != 0)
                    Load(new FileId(file));
            }

            void Load(FileId? file)
            {
                if (file != null)
                    loads.Add(textureManager.GetTexture(file.Value).AsTask());
            }
        }

        private async ValueTask MakeMeshes(WMO wmo, List<WorldMapObjectGroup> groups, List<(IMesh, Material[])> result, List<(IMesh, Material[])>? water)
        {
            // the materials below then find them loaded
            var textures = await Task.WhenAll(LoadTextures(wmo, groups));

            await engine.EnterThreadPool;
            var prepared = new (MeshData Mesh, Vector4[]? MoreCoordinates)[groups.Count];
            try
            {
                for (int g = 0; g < groups.Count; ++g)
                    if (groups[g].Batches != null)
                        prepared[g] = PrepareMesh(wmo, groups[g]);
            }
            finally
            {
                await engine.EnterGameLoop;
            }

            for (int g = 0; g < groups.Count; ++g)
            {
                var group = groups[g];
                if (loadBudget.IsExceeded())
                    await engine.NextFrame;

                if (group.Batches == null)
                {
                    group.Dispose();
                    continue;
                }

                var (wmoMeshData, moreCoordinates) = prepared[g];
                var wmoMesh = meshManager.CreateMesh(wmoMeshData);
                
                wmoMesh.SetSubmeshCount(group.Batches.Length + 1); // + 1 for collision only submesh
                int j = 0;
                LayerCoordinates? layerCoordinates = moreCoordinates == null ? null : new LayerCoordinates(this, moreCoordinates);
                Material[] materials = new Material[group.Batches.Length];
                foreach (var batch in group.Batches)
                {
                    wmoMesh.SetSubmeshIndicesRange(j++, (int)batch.startIndex, batch.count);
                    var mat = CreateMaterial(wmo, group, batch.material_id, out var tex1, out var tex2, out var tex3);
                    var data = mat.MaterialData;
                    var flags = wmo.Materials[batch.material_id].flags;
                    var wrapU = flags.HasFlagFast(WorldMapObjectMaterial.Flags.clamp_s) ? WrapMode.ClampToEdge : WrapMode.Repeat;
                    var wrapV = flags.HasFlagFast(WorldMapObjectMaterial.Flags.clamp_t) ? WrapMode.ClampToEdge : WrapMode.Repeat;

                    if (tex1 != null)
                    {
                        var tex = await textureManager.GetTexture(tex1.Value);
                        mat.KeepAlive(tex); // sampled bindlessly via texture1Index
                        data.texture1Index = engine.TextureManager.GetBindlessIndex(tex, wrapU, wrapV);
                    }
                    if (tex2 != null)
                    {
                        var tex = await textureManager.GetTexture(tex2.Value);
                        mat.KeepAlive(tex); // sampled bindlessly via texture2Index
                        data.texture2Index = engine.TextureManager.GetBindlessIndex(tex, wrapU, wrapV);
                    }
                    if (tex3 != null && WmoShaders.UsesThirdTexture(data.shader_id))
                    {
                        var tex = await textureManager.GetTexture(tex3.Value);
                        mat.KeepAlive(tex); // sampled bindlessly via texture3Index
                        data.texture3Index = engine.TextureManager.GetBindlessIndex(tex, wrapU, wrapV);
                    }
                    if (data.shader_id == (int)WmoPixelShader.Layers)
                    {
                        var fourth = wmo.Materials[batch.material_id].texture4Name;
                        var heights = wmo.Materials[batch.material_id].layerHeights;
                        var reflection = wmo.Materials[batch.material_id].reflectionName;
                        data.layer_mask = (tex1 != null ? 1 : 0) | (tex2 != null ? 2 : 0);
                        if (layerCoordinates != null)
                        {
                            mat.KeepAliveResource(layerCoordinates);
                            data.more_uv = layerCoordinates.Offset;
                            data.layer_mask |= (tex3 != null ? 4 : 0) | (fourth != null ? 8 : 0);
                        }

                        async ValueTask<BindlessTextureId> Load(FileId file)
                        {
                            var tex = await textureManager.GetTexture(file);
                            mat.KeepAlive(tex);
                            return engine.TextureManager.GetBindlessIndex(tex, wrapU, wrapV);
                        }
                        if (fourth != null)
                            data.texture4Index = await Load(fourth.Value);
                        if (reflection != null)
                            data.reflectionIndex = await Load(reflection.Value);
                        if (heights.First != 0)
                            data.height1Index = await Load(new FileId(heights.First));
                        if (heights.Second != 0)
                            data.height2Index = await Load(new FileId(heights.Second));
                        if (heights.Third != 0)
                            data.height3Index = await Load(new FileId(heights.Third));
                        if (heights.Fourth != 0)
                            data.height4Index = await Load(new FileId(heights.Fourth));
                    }
                    mat.SetMaterialData(ref data);

                    materials[j - 1] = mat;
                }

                if (group.CollisionOnlyIndices.Length > 0)
                    wmoMesh.SetSubmeshIndicesRange(j++, group.Indices.Length, group.CollisionOnlyIndices.Length);

                wmoMesh.RebuildIndices();
                result.Add((wmoMesh, materials));

                if (group.Header.flags.HasFlagFast(WorldMapObjectGroupFlags.HasWater))
                {
                    var (liquidVertices, liquidIndices) = woWMeshManager.GenerateWmoWaterMesh(in group.Liquid);
                    var waterMesh = meshManager.CreateMesh(liquidVertices, liquidIndices);
                    Material[] liquidMaterials = new Material[1];
                    liquidMaterials[0] = woWMeshManager.GetLiquidMaterial(group.Liquid.realLiquidType);
                    result.Add((waterMesh, liquidMaterials));
                    water?.Add((waterMesh, liquidMaterials));
                }

                group.Dispose();
            }
            GC.KeepAlive(textures);
        }

        /// <summary>What can be done on any thread</summary>
        private static (MeshData Mesh, Vector4[]? MoreCoordinates) PrepareMesh(WMO wmo, WorldMapObjectGroup group)
        {
            ushort[] indices = new ushort[group.Indices.Length + group.CollisionOnlyIndices.Length];
            Array.Copy(group.Indices.AsArray(), indices, group.Indices.Length);
            Array.Copy(group.CollisionOnlyIndices, 0, indices, group.Indices.Length, group.CollisionOnlyIndices.Length);
            var wmoMeshData = new MeshData(group.Vertices.AsArray(), group.Normals.AsArray(), group.UVs.Count >= 1 ? group.UVs[0].AsArray() : null,
                indices, group.Vertices.Length, group.Indices.Length,
                group.UVs.Count >= 2 ? group.UVs[1].AsArray() : null, group.VertexColors?.AsArray(),
                // older buildings blend their layers with the only colors they have
                LayerColors(wmo, group) ?? (group.VertexColors2 ?? group.VertexColors)?.AsArray());
            // the third and the fourth coordinates of the materials of four layers: a vertex has room for two
            Vector4[]? moreCoordinates = group.UVs.Count >= 4 && HasLayers(wmo, group) ? MoreCoordinates(group) : null;
            return (wmoMeshData, moreCoordinates);
        }

        private static bool HasLayers(WMO wmo, WorldMapObjectGroup group)
        {
            foreach (var batch in group.Batches!)
                if (wmo.Materials[batch.material_id].shader == WorldMapObjectMaterial.LayeredShader)
                    return true;
            return false;
        }

        /// <summary>The second colors of a group which has materials of several layers: how much of each layer, and
        /// in the alpha what the other materials lay their two layers by. Null for the groups without such materials.</summary>
        private static TheMaths.Color[]? LayerColors(WMO wmo, WorldMapObjectGroup group)
        {
            if (group.LayerWeights == null)
                return null;
            var weights = group.LayerWeights.AsArray();
            var blend = group.VertexColors2?.AsArray();
            var colors = new TheMaths.Color[group.Vertices!.Length];
            for (int i = 0; i < colors.Length && i < group.LayerWeights.Length; ++i)
                colors[i] = new TheMaths.Color(weights[i].R, weights[i].G, weights[i].B, blend != null ? blend[i].A : (byte)255);
            // the vertices of the materials of several layers have in the alpha how dark it is in the corners
            foreach (var batch in group.Batches!)
            {
                if (wmo.Materials[batch.material_id].shader != WorldMapObjectMaterial.LayeredShader)
                    continue;
                for (int i = 0; i < batch.count; ++i)
                {
                    int vertex = group.Indices![(int)batch.startIndex + i];
                    if (vertex < colors.Length && vertex < group.LayerWeights.Length)
                        colors[vertex] = weights[vertex];
                }
            }
            return colors;
        }

        private static Vector4[] MoreCoordinates(WorldMapObjectGroup group)
        {
            var third = group.UVs[2];
            var fourth = group.UVs[3];
            var result = new Vector4[Math.Min(third.Length, fourth.Length)];
            for (int i = 0; i < result.Length; ++i)
                result[i] = new Vector4(third[i], fourth[i].X, fourth[i].Y);
            return result;
        }

        // has to match wmo.vert; one slot = 16 kB
        private const uint MoreCoordinatesBinding = 5;
        private const int MoreCoordinatesSlot = 1024;
        private IStaticGlobalBuffer<Vector4>? moreCoordinatesBuffer;
        private readonly System.Collections.Concurrent.ConcurrentQueue<(int Offset, int Count)> forgottenCoordinates = new();

        /// <summary>The part of the global buffer with the coordinates of a group. The materials which use it hold it;
        /// with the last of them it goes back.</summary>
        private sealed class LayerCoordinates
        {
            private readonly WmoManager manager;
            private readonly int count;
            public readonly int Offset;

            public LayerCoordinates(WmoManager manager, Vector4[] coordinates)
            {
                this.manager = manager;
                count = coordinates.Length;
                // what nobody uses any more is given back here and not in the finalizer, which has a thread of its own
                while (manager.forgottenCoordinates.TryDequeue(out var forgotten))
                    manager.moreCoordinatesBuffer!.Free(forgotten.Offset, forgotten.Count);
                manager.moreCoordinatesBuffer ??= manager.engine.CreateStaticGlobalBuffer<Vector4>(MoreCoordinatesBinding, MoreCoordinatesSlot, 256);
                Offset = manager.moreCoordinatesBuffer.Allocate(count);
                manager.moreCoordinatesBuffer.Write(Offset, coordinates);
            }

            ~LayerCoordinates()
            {
                manager.forgottenCoordinates.Enqueue((Offset, count));
            }
        }

        private Material<WmoMaterialData> CreateMaterial(WMO wmo, WorldMapObjectGroup group, int materialId, out FileId? tex1, out FileId? tex2, out FileId? tex3)
        {
            ref readonly var materialDef = ref wmo.Materials[materialId];
            var pipeline = GetPipeline(materialDef.blendMode,materialDef.flags.HasFlagFast(WorldMapObjectMaterial.Flags.unculled));
            var mat = materialManager.CreateMaterial<WmoMaterialData>(pipeline);

            WmoMaterialData data = new WmoMaterialData()
            {
                shader_id = (int)WmoShaders.GetPixelShader(materialDef.shader),
                vertex_shader = (int)WmoShaders.GetVertexShader(materialDef.shader),
                translucent = 0,
                // the newest buildings have colors to lay their layers by or show the first layer only
                one_layer = gameFiles.WoWVersion >= GameFilesVersion.Retail && group.VertexColors2 == null ? 1 : 0,
            };
            //mat.SetUniform("notSupported", 0.0f);
            float alphaTest = 0.003921568f; // 1/255

            if (materialDef.blendMode == GxBlendMode.GxBlend_Opaque)
            {
                alphaTest = -1.0f;
            }
            else if (materialDef.blendMode == GxBlendMode.GxBlend_AlphaKey)
            {
                alphaTest = 0.878431372f; // 224/255
            }
            else if (materialDef.blendMode == GxBlendMode.GxBlend_Alpha)
            {
            }
            else if (materialDef.blendMode == GxBlendMode.GxBlend_Add)
            {
            }
            else if (materialDef.blendMode == GxBlendMode.GxBlend_Mod)
            {
            }
            else if (materialDef.blendMode == GxBlendMode.GxBlend_Mod2x)
            {
            }
            else if (materialDef.blendMode == GxBlendMode.GxBlend_ModAdd)
            {
            }
            else
            {
                alphaTest = -1.0f;
                //mat.SetUniform("notSupported", 1);
            }

            data.alphaTest = alphaTest;
            data.unlit = materialDef.flags.HasFlagFast(WorldMapObjectMaterial.Flags.unlit) ? 1 : 0;
            data.brightAtNight =
                materialDef.flags.HasFlagFast(WorldMapObjectMaterial.Flags.brightAtNight) ? 1 : 0;
            data.interior =
                group.Header.flags.HasFlagFast(WorldMapObjectGroupFlags.Interior) && group.VertexColors != null ? 1 : 0;

            tex1 = materialDef.texture1Name;
            tex2 = materialDef.texture2Name;
            tex3 = materialDef.texture3Name;
            mat.KeepAlive(textureManager.EmptyTexture); // sampled bindlessly via texture1Index/texture2Index
            data.texture1Index = engine.TextureManager.GetBindlessIndex(textureManager.EmptyTexture);
            // a layer which the material doesn't have adds nothing
            mat.KeepAlive(textureManager.NoTexture);
            data.texture2Index = engine.TextureManager.GetBindlessIndex(textureManager.NoTexture);
            data.texture3Index = data.texture2Index;
            data.texture4Index = data.texture2Index;
            data.reflectionIndex = data.texture2Index;
            // a layer without a height is as high as can be, which a picture which is not see-through says
            mat.KeepAlive(textureManager.UntexturedTexture);
            data.height1Index = engine.TextureManager.GetBindlessIndex(textureManager.UntexturedTexture);
            data.height2Index = data.height1Index;
            data.height3Index = data.height1Index;
            data.height4Index = data.height1Index;
            data.more_uv = -1;

            mat.SetMaterialData(ref data);
            return mat;
        }

        public void Dispose()
        {
            foreach (var wmo in meshes.Values)
            {
                if (wmo != null && wmo.TryGetTarget(out var target)) // null = a building which can't be read
                    target.Dispose(meshManager);
            }
            meshes.Clear();
        }
    }
}
