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
        };

        public class WmoInstance
        {
            public List<(IMesh, Material[])> meshes = new();

            public IEnumerable<(IMesh, Material[])> Meshes => meshes;

            public WMO wmoData;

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
            }
        }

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
            Engine engine)
        {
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

            var wmo = WMO.Read(new MemoryBinaryReader(bytes), gameFiles.WoWVersion);
            bytes.Dispose();

            List<WorldMapObjectGroup> groups = new();
            for (int i = 0; i < wmo.Header.nGroups; ++i)
            {
                FileId groupFile;
                if (wmo.GroupFileDataIdsPerLods != null)
                    groupFile = wmo.GroupFileDataIdsPerLods[0, i];
                else
                    groupFile = path.Replace(".wmo", "_" + i.ToString().PadLeft(3, '0') + ".wmo", StringComparison.OrdinalIgnoreCase);
                
                var bytesGroup = await gameFiles.ReadFile(groupFile);
                if (bytesGroup == null)
                    continue;

                await engine.EnterThreadPool;
                var group = new WorldMapObjectGroup(new MemoryBinaryReader(bytesGroup), in wmo.Header);
                bytesGroup.Dispose();
                await engine.EnterGameLoop;

                // bazaarfacade03 and cathy_facade01 - LODs for stormwind used by portal culling,
                // but gives poor results without portal culling
                if (group.Header.uniqueID is 2625 or 2624)
                    continue;
                groups.Add(group);
            }

            var wmoInstance = new WmoInstance()
            {
                wmoData = wmo
            };

            foreach (var group in groups)
            {
                if (group.Batches == null)
                {
                    group.Dispose();
                    continue;
                }

                await engine.EnterThreadPool;
                ushort[] indices = new ushort[group.Indices.Length + group.CollisionOnlyIndices.Length];
                Array.Copy(group.Indices.AsArray(), indices, group.Indices.Length);
                Array.Copy(group.CollisionOnlyIndices, 0, indices, group.Indices.Length, group.CollisionOnlyIndices.Length);
                var wmoMeshData = new MeshData(group.Vertices.AsArray(), group.Normals.AsArray(), group.UVs.Count >= 1 ? group.UVs[0].AsArray() : null,
                    indices, group.Vertices.Length, group.Indices.Length,
                    group.UVs.Count >= 2 ? group.UVs[1].AsArray() : null, group.VertexColors?.AsArray(),
                    // older buildings blend their layers with the only colors they have
                    LayerColors(group) ?? (group.VertexColors2 ?? group.VertexColors)?.AsArray());
                // the other two layers of the materials of four: the same shape with their coordinates
                MeshData? restOfLayers = group.LayerWeights != null && group.UVs.Count >= 4 && HasLayers(wmo, group)
                    ? new MeshData(wmoMeshData.Vertices, wmoMeshData.Normals, group.UVs[2].AsArray(), indices, group.Vertices.Length,
                        group.Indices.Length, group.UVs[3].AsArray(), wmoMeshData.Colors, wmoMeshData.Colors2)
                    : null;
                await engine.EnterGameLoop;

                var wmoMesh = meshManager.CreateMesh(wmoMeshData);
                
                wmoMesh.SetSubmeshCount(group.Batches.Length + 1); // + 1 for collision only submesh
                int j = 0;
                List<(Material Material, int Start, int Count)>? restMaterials = null;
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
                        var third = wmo.Materials[batch.material_id].texture3Name;
                        var fourth = wmo.Materials[batch.material_id].texture4Name;
                        data.layer_mask = (tex1 != null ? 1 : 0) | (tex2 != null ? 2 : 0);
                        if (restOfLayers != null)
                            data.layer_mask |= (third != null ? 4 : 0) | (fourth != null ? 8 : 0);
                        if ((data.layer_mask & 12) != 0)
                        {
                            var rest = materialManager.CreateMaterial<WmoMaterialData>(GetPipeline(GxBlendMode.GxBlend_Add,
                                flags.HasFlagFast(WorldMapObjectMaterial.Flags.unculled)));
                            var restData = data;
                            restData.shader_id = (int)WmoPixelShader.LayersRest;
                            restData.alphaTest = -1;
                            if (third != null)
                            {
                                var tex = await textureManager.GetTexture(third.Value);
                                rest.KeepAlive(tex);
                                restData.texture1Index = engine.TextureManager.GetBindlessIndex(tex, wrapU, wrapV);
                            }
                            if (fourth != null)
                            {
                                var tex = await textureManager.GetTexture(fourth.Value);
                                rest.KeepAlive(tex);
                                restData.texture2Index = engine.TextureManager.GetBindlessIndex(tex, wrapU, wrapV);
                            }
                            rest.SetMaterialData(ref restData);
                            (restMaterials ??= new()).Add((rest, (int)batch.startIndex, batch.count));
                        }
                    }
                    mat.SetMaterialData(ref data);

                    materials[j - 1] = mat;
                }

                if (restMaterials != null)
                {
                    var restMesh = meshManager.CreateMesh(restOfLayers!.Value);
                    restMesh.SetSubmeshCount(restMaterials.Count);
                    var restOnly = new Material[restMaterials.Count];
                    for (int rest = 0; rest < restOnly.Length; ++rest)
                    {
                        restMesh.SetSubmeshIndicesRange(rest, restMaterials[rest].Start, restMaterials[rest].Count);
                        restOnly[rest] = restMaterials[rest].Material;
                    }
                    restMesh.RebuildIndices();
                    wmoInstance.meshes.Add((restMesh, restOnly));
                }

                if (group.CollisionOnlyIndices.Length > 0)
                    wmoMesh.SetSubmeshIndicesRange(j++, group.Indices.Length, group.CollisionOnlyIndices.Length);

                wmoMesh.RebuildIndices();
                wmoInstance.meshes.Add((wmoMesh, materials));

                if (group.Header.flags.HasFlagFast(WorldMapObjectGroupFlags.HasWater))
                {
                    var (liquidVertices, liquidIndices) = woWMeshManager.GenerateWmoWaterMesh(in group.Liquid);
                    var waterMesh = meshManager.CreateMesh(liquidVertices, liquidIndices);
                    Material[] liquidMaterials = new Material[1];
                    liquidMaterials[0] = woWMeshManager.GetLiquidMaterial(group.Liquid.realLiquidType);
                    wmoInstance.meshes.Add((waterMesh, liquidMaterials));
                }

                group.Dispose();
            }

            meshes.Add(path, new WeakReference<WmoInstance>(wmoInstance));
            completion.SetResult(wmoInstance);
            meshesCurrentlyLoaded.Remove(path);
            return wmoInstance;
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
        private static TheMaths.Color[]? LayerColors(WorldMapObjectGroup group)
        {
            if (group.LayerWeights == null)
                return null;
            var weights = group.LayerWeights.AsArray();
            var blend = group.VertexColors2?.AsArray();
            var colors = new TheMaths.Color[group.Vertices.Length];
            for (int i = 0; i < colors.Length && i < group.LayerWeights.Length; ++i)
                colors[i] = new TheMaths.Color(weights[i].R, weights[i].G, weights[i].B, blend != null ? blend[i].A : (byte)255);
            return colors;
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

            mat.SetMaterialData(ref data);
            return mat;
        }

        public void Dispose()
        {
            foreach (var wmo in meshes.Values)
            {
                if (wmo.TryGetTarget(out var target))
                    target.Dispose(meshManager);
            }
            meshes.Clear();
        }
    }
}
