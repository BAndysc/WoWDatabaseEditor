using System.Runtime.InteropServices;
using TheEngine.Handles;
using WDE.Common.Utils;
using TheEngine.Entities;
using TheEngine.Interfaces;
using Veldrid;
using WDE.MapRenderer.StaticData;
using WDE.MpqReader.DBC;
using WDE.MpqReader.Structures;

namespace WDE.MapRenderer.Managers
{
    public class WoWMeshManager : System.IDisposable
    {
        private readonly IMeshManager meshManager;
        private readonly IRenderManager renderManager;
        private readonly ITextureManager textureManager;
        private readonly LightingManager lightingManager;
        private readonly TimeManager timeManager;
        private readonly LiquidObjectStore liquidObjectStore;
        private readonly LiquidTypeStore liquidTypeStore;
        private readonly LiquidMaterialStore liquidMaterialStore;
        private IMesh chunkMesh;

        // water.png, owned for this manager's lifetime so its bindless slot (waterTexIndex) stays valid.
        private readonly ITexture waterTexture;
        private readonly IMaterialManager materialManager;
        private readonly WoWTextureManager woWTextureManager;

        // liquids which are a moving picture, like lava and slime: by LiquidType, null = it is water
        private readonly Dictionary<uint, AnimatedLiquid?> liquids = new();
        private readonly TheEngine.Resources.Pipeline liquidPipeline;
        private const int MaxLiquidFrames = 30;
        private const double LiquidFrameMs = 60;
        private const float LiquidTextureSize = 2 * Constants.UnitSize;
        private const float SlimeOpacity = 0.9f;
        // lava shines: brighter than white where the view shows such colors
        private const float MagmaGlow = 1.5f;

        private readonly record struct ColoredWater(Material<water_material_data_t> Material, Vector4 Deep, Vector4 Shallow);
        private readonly Dictionary<uint, ColoredWater> coloredWaters = new();
        private readonly TheEngine.Resources.Pipeline waterPipeline;

        private sealed class AnimatedLiquid
        {
            public required Material<LiquidMaterialData> Material;
            public readonly List<ITexture> Frames = new();
            public float Opacity;
            public float Glow;
            /// <summary>Mist has the color of its type, and its picture only says where it is thick</summary>
            public Vector4 MistColor;
        }

        [StructLayout(LayoutKind.Sequential, Pack = 4)]
        public struct LiquidMaterialData
        {
            public BindlessTextureId textureIndex;
            public BindlessTextureId nextTextureIndex;
            public float blend;
            public float opacity;
            public float glow;
            public float textureSize;
            public float flow;
            public int depthIndex; // the depth of the scene: mist is as thick as there is of it before the ground
            public Vector4 mistColor; // alpha above 0: mist of this color, the picture says how thick
        }

        [StructLayout(LayoutKind.Sequential, Pack = 4)]
        public struct water_material_data_t
        {
            public Vector4 color;
            public Vector4 deepColor;
            public Vector4 shallowColor;
            // bindless slots: x = water normal/offset texture, y = scene color RT, z = scene depth RT
            public int waterTexIndex;
            public int sceneColorIndex;
            public int depthTexIndex;
            public int pad;
        };

        public WoWMeshManager(IMeshManager meshManager,
            IRenderManager renderManager,
            IShaderManager shaderManager,
            IPipelineManager pipelineManager,
            ITextureManager textureManager, 
            IMaterialManager materialManager,
            LightingManager lightingManager,
            TimeManager timeManager,
            WoWTextureManager woWTextureManager,
            LiquidObjectStore liquidObjectStore,
            LiquidTypeStore liquidTypeStore,
            LiquidMaterialStore liquidMaterialStore)
        {
            this.meshManager = meshManager;
            this.renderManager = renderManager;
            this.textureManager = textureManager;
            this.lightingManager = lightingManager;
            this.timeManager = timeManager;
            this.materialManager = materialManager;
            this.woWTextureManager = woWTextureManager;
            this.liquidObjectStore = liquidObjectStore;
            this.liquidTypeStore = liquidTypeStore;
            this.liquidMaterialStore = liquidMaterialStore;
            chunkMesh = meshManager.CreateMesh(ChunkMesh.Create());

            var shader = shaderManager.LoadShader("data/water.json");
            var pipeline = pipelineManager.CreatePipeline(shader, PrimitiveTopology.TriangleList, new GraphicsPipelineDescription()
            {
                BlendState = BlendStateDescription.SingleDisabled,
                RasterizerState = RasterizerStateDescription.CullNone,
                DepthStencilState = new DepthStencilStateDescription()
                {
                    DepthWriteEnabled = false,
                    DepthComparison = ComparisonKind.LessEqual,
                    DepthTestEnabled = true
                }
            }, false);
            waterPipeline = pipeline;
            WaterMaterial = materialManager.CreateMaterial<water_material_data_t>(pipeline);
            // WaterMaterial.Culling = CullingMode.Off;
            // WaterMaterial.ZWrite = false;
            // WaterMaterial.SourceBlending = Blending.SrcAlpha;
            // WaterMaterial.DestinationBlending = Blending.OneMinusSrcAlpha;
            // WaterMaterial.BlendingEnabled = true;
            waterTexture = textureManager.LoadTexture("textures/water.png");

            liquidPipeline = pipelineManager.CreatePipeline(shaderManager.LoadShader("data/liquid.json"), PrimitiveTopology.TriangleList, new GraphicsPipelineDescription()
            {
                BlendState = BlendStateDescription.SingleAlphaBlend,
                RasterizerState = RasterizerStateDescription.CullNone,
                DepthStencilState = new DepthStencilStateDescription()
                {
                    DepthWriteEnabled = false,
                    DepthComparison = ComparisonKind.LessEqual,
                    DepthTestEnabled = true
                }
            }, false);
        }

        /// <summary>The material of a liquid of LiquidType: its own for lava and slime, the one of water for everything else.</summary>
        public Material GetLiquidMaterial(uint liquidType)
        {
            if (coloredWaters.TryGetValue(liquidType, out var colored))
                return colored.Material;
            if (liquidTypeStore.TryGetValue((int)liquidType, out var type) &&
                type.MaterialId == LiquidType.ColoredWaterMaterial && type.Color0 != 0)
            {
                // water like any other, but of the colors of its type and not of those of the sea of the place
                colored = new ColoredWater(materialManager.CreateMaterial<water_material_data_t>(waterPipeline), ToColor(type.Color1), ToColor(type.Color0));
                coloredWaters[liquidType] = colored;
                return colored.Material;
            }

            if (!liquids.TryGetValue(liquidType, out var liquid))
                liquids[liquidType] = liquid = CreateAnimatedLiquid(liquidType);
            return liquid == null ? WaterMaterial : liquid.Material;
        }

        private static Vector4 ToColor(uint argb) =>
            new(((argb >> 16) & 0xFF) / 255f, ((argb >> 8) & 0xFF) / 255f, (argb & 0xFF) / 255f, 1);

        private void SetWaterColors(Material<water_material_data_t> material, Vector4 deep, Vector4 shallow)
        {
            water_material_data_t data = default;
            data.color = new Vector4(0.28f, 1, 0.95f, 0.4f);
            data.deepColor = deep with { W = 0.55f };
            data.shallowColor = shallow with { W = 0.85f };
            data.waterTexIndex = textureManager.GetBindlessIndex(waterTexture);
            data.sceneColorIndex = renderManager.OpaqueTextureBindlessIndex;
            data.depthTexIndex = renderManager.DepthTextureBindlessIndex;
            material.SetMaterialData(ref data);
        }

        private AnimatedLiquid? CreateAnimatedLiquid(uint liquidType)
        {
            if (!liquidTypeStore.TryGetValue((int)liquidType, out var type) || (type.Frames == null ? string.IsNullOrEmpty(type.Texture0) : type.Frames.Length == 0))
                return null;
            bool mist = type.MaterialId == LiquidType.MistMaterial && type.Color0 != 0;
            if (!mist && type.Kind is not (LiquidKind.Magma or LiquidKind.Slime))
                return null;

            var liquid = new AnimatedLiquid
            {
                Material = materialManager.CreateMaterial<LiquidMaterialData>(liquidPipeline),
                Opacity = mist ? MistOpacity * (type.Color0 >> 24) / 255f : type.Kind == LiquidKind.Slime ? SlimeOpacity : 1,
                Glow = !mist && type.Kind == LiquidKind.Magma ? MagmaGlow : 1,
                MistColor = mist ? ToColor(type.Color0) : default
            };
            ShowFrame(liquid, woWTextureManager.EmptyTexture, woWTextureManager.EmptyTexture, 0);
            if (type.Frames != null)
                LoadFrames(liquid, type.Frames).AsTask().ListenErrors();
            else
                LoadFrames(liquid, type.Texture0).AsTask().ListenErrors();
            return liquid;
        }

        // the frames by the numbers of their files
        private async ValueTask LoadFrames(AnimatedLiquid liquid, uint[] files)
        {
            for (int frame = 0; frame < files.Length && frame < MaxLiquidFrames; ++frame)
            {
                if (files[frame] == 0)
                    continue;
                var loaded = await woWTextureManager.GetTexture(new FileId(files[frame]));
                if (loaded != woWTextureManager.EmptyTexture)
                    liquid.Frames.Add(loaded);
            }
        }

        // the name of the texture has the place of the number of the frame in it, when there are frames
        private async ValueTask LoadFrames(AnimatedLiquid liquid, string texture)
        {
            const string frameNumber = "%d";
            const string extension = ".blp";
            if (!texture.EndsWith(extension, StringComparison.OrdinalIgnoreCase))
                texture += extension;
            bool animated = texture.Contains(frameNumber);
            for (int frame = 1; frame <= (animated ? MaxLiquidFrames : 1); ++frame)
            {
                var loaded = await woWTextureManager.GetTexture(texture.Replace(frameNumber, frame.ToString()));
                if (loaded == woWTextureManager.EmptyTexture)
                    break;
                liquid.Frames.Add(loaded);
            }
        }

        private void ShowFrame(AnimatedLiquid liquid, ITexture current, ITexture next, float blend)
        {
            var data = new LiquidMaterialData
            {
                textureIndex = textureManager.GetBindlessIndex(current),
                nextTextureIndex = textureManager.GetBindlessIndex(next),
                blend = blend,
                opacity = liquid.Opacity,
                glow = liquid.Glow,
                textureSize = liquid.MistColor.W > 0 ? MistTextureSize : LiquidTextureSize,
                // a liquid of one picture would stand still: it flows instead
                flow = liquid.Frames.Count == 1 ? StillLiquidFlow : 0,
                depthIndex = renderManager.DepthTextureBindlessIndex,
                mistColor = liquid.MistColor
            };
            liquid.Material.SetMaterialData(ref data);
        }

        // repeats of the picture in a second
        private const float StillLiquidFlow = 0.02f;
        // mist where it is the thickest
        private const float MistOpacity = 0.75f;
        private const float MistTextureSize = 12 * Constants.UnitSize;

        private void AnimateLiquids()
        {
            double frame = Environment.TickCount64 / LiquidFrameMs;
            foreach (var liquid in liquids.Values)
            {
                if (liquid == null || liquid.Frames.Count == 0)
                    continue;
                int current = (int)(frame % liquid.Frames.Count);
                ShowFrame(liquid, liquid.Frames[current], liquid.Frames[(current + 1) % liquid.Frames.Count], (float)(frame - Math.Floor(frame)));
            }
        }

        public void Render()
        {
            AnimateLiquids();
            var light = lightingManager.CurrentLight;
            if (light.HasLight)
            {
                SetWaterColors(WaterMaterial, light.GetColor(LightIntParamType.OceanDeep), light.GetColor(LightIntParamType.OceanShallow));
            }
            // the pictures of the scene which the water looks through can change, e.g. with the size of the view
            foreach (var colored in coloredWaters.Values)
                SetWaterColors(colored.Material, colored.Deep, colored.Shallow);
        }
        
        public Material<water_material_data_t> WaterMaterial { get; }

        public IMesh MeshOfChunk => chunkMesh;

        public (Vector3[], ushort[]) GenerateGiganticWaterMesh(float height)
        {
            Vector3[] vertices;
            ushort[] indices;
            var offset = new Vector3(0, 0, height);
            vertices = new Vector3[4]
            {
                offset + new Vector3(0, 0, 0),
                offset + new Vector3(-Constants.BlockSize, 0, 0),
                offset + new Vector3(-Constants.BlockSize, -Constants.BlockSize, 0),
                offset + new Vector3(0, -Constants.BlockSize, 0),
            };
            indices = new ushort[2 * 3]
            {
                0, 1, 2,
                0, 2, 3
            };
            return (vertices, indices);
        }

        private const int NoLiquidTile = 15;

        public (Vector3[], ushort[]) GenerateWmoWaterMesh(in WorldMapObjectLiquid liquid)
        {
            var tilecount = liquid.liquidTilesX * liquid.liquidTilesY;
            var vertCount = (liquid.liquidVertsY) * (liquid.liquidVertsX);
            Vector3[] vertices = new Vector3[vertCount];
            ushort[] liquidIndices = new ushort[tilecount * 2 * 3];
            
            for (int vertY = 0; vertY < liquid.liquidVertsY; ++vertY)
            {
                var y_pos = liquid.liquidCornerCoords.Y + vertY * Constants.UnitSize;
                for (int vertX = 0; vertX < liquid.liquidVertsX; ++vertX)
                {
                    var x_pos = liquid.liquidCornerCoords.X + vertX * Constants.UnitSize;
                    vertices[vertY * liquid.liquidVertsX + vertX] = new Vector3(x_pos, y_pos, liquid.vertices[vertY * liquid.liquidVertsX + vertX].Height);
                }
            }

            int index = 0;
            for (int tileY = 0; tileY < liquid.liquidTilesY; ++tileY)
            {
                for (int tileX = 0; tileX < liquid.liquidTilesX; ++tileX)
                {
                    // the low bits are the kind of the liquid in old buildings, all of them set = nothing is there
                    bool renderState = (liquid.tileFlags![tileX + (tileY * liquid.liquidTilesX)] & NoLiquidTile) != NoLiquidTile;

                    if (!renderState)
                        continue;

                    var vertexIndex = tileY * liquid.liquidVertsX + (tileX);
                    int tl = vertexIndex;
                    int tr = tl + 1;
                    int bl = vertexIndex + liquid.liquidVertsX; // +mhwo width is a new row
                    int br = bl + 1;

                    // 1st triangle
                    liquidIndices[index++] = (ushort)tl;
                    liquidIndices[index++] = (ushort)bl;
                    liquidIndices[index++] = (ushort)tr;
                    // 2nd triangle
                    liquidIndices[index++] = (ushort)tr;
                    liquidIndices[index++] = (ushort)bl;
                    liquidIndices[index++] = (ushort)br;
                }
            }

            return (vertices, liquidIndices);
        }
        
        public (Vector3[], ushort[]) GenerateWaterMesh(ref MH2OLiquidInstance mh2o)
        {
            Vector3[] vertices = Array.Empty<Vector3>();
            ushort[] indices = Array.Empty<ushort>();

            var format = mh2o.LiquidVertexFormat;

            // optimized path
            if ((format == 2 || mh2o.IsSingleHeight || mh2o.HeightMap == null) && mh2o.RenderBitArray == Bitset64.Full)
            {
                var offset = new Vector3(-mh2o.Y_Offset * Constants.UnitSize, -mh2o.X_Offset * Constants.UnitSize, mh2o.MinHeightLevel);
                vertices = new Vector3[4]
                {
                    offset + new Vector3(0, 0, 0),
                    offset + new Vector3(-Constants.UnitSize * mh2o.Height, 0, 0),
                    offset + new Vector3(-Constants.UnitSize * mh2o.Height, -Constants.UnitSize * mh2o.Width, 0),
                    offset + new Vector3(0, -Constants.UnitSize * mh2o.Width, 0),
                };
                indices = new ushort[2 * 3]
                {
                    0, 1, 2,
                    0, 2, 3
                };
            }
            else
            {
                var tilecount = mh2o.Width * mh2o.Height;
                var vertCount = (mh2o.Height + 1) * (mh2o.Width + 1);
                vertices = new Vector3[vertCount];
                indices = new ushort[tilecount * 2 * 3];
                for (int y = 0; y < mh2o.Height + 1; ++y)
                {
                    for (int x = 0; x < mh2o.Width + 1; ++x)
                    {
                        var v_index = y * (mh2o.Width + 1) + x;
                        vertices[v_index] = new Vector3(-Constants.UnitSize * (y + mh2o.Y_Offset), -Constants.UnitSize * (x + mh2o.X_Offset), mh2o.HeightMap?[v_index] ?? mh2o.MinHeightLevel);
                    }
                }
                int index = 0;
                for (int tileY = 0; tileY < mh2o.Height; ++tileY)
                {
                    for (int tileX = 0; tileX < mh2o.Width; ++tileX) // X
                    {
                        bool renderState = mh2o.RenderBitArray[(tileY) * mh2o.Width + (tileX)];

                        if (!renderState)
                            continue;

                        var vertexIndex = ((tileY)) * (mh2o.Width + 1) + (tileX);
                        int tl = vertexIndex;
                        int tr = tl + 1;
                        int bl = vertexIndex + (mh2o.Width + 1); // +mhwo width is a new row
                        int br = bl + 1;

                        // 1st triangle
                        indices[index++] = (ushort)tl;
                        indices[index++] = (ushort)bl;
                        indices[index++] = (ushort)tr;
                        // 2nd triangle
                        indices[index++] = (ushort)tr;
                        indices[index++] = (ushort)bl;
                        indices[index++] = (ushort)br;
                    }
                }
            }
            return (vertices, indices);
        }
        
        public void Dispose()
        {
            meshManager.DisposeMesh(chunkMesh);
            chunkMesh = null!;
        }
    }
}