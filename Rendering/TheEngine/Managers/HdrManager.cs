using System.Runtime.InteropServices;
using TheEngine.ECS;
using TheEngine.Entities;
using TheEngine.Handles;
using TheEngine.Interfaces;
using TheEngine.Rendering;
using TheEngine.Resources;
using Veldrid;

namespace TheEngine.Managers;

/// <summary>Draws <see cref="Bloom"/> and <see cref="ToneMapping"/>: turns the HDR scene into an image for the
/// screen (see hdr.frag). While there is neither of them, the scene is not HDR at all.</summary>
internal sealed partial class HdrManager : IDisposable
{
    private enum Pass
    {
        Bright,
        Shrink,
        Grow,
        Resolve
    }

    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    private struct MaterialData_t
    {
        public int pass; // Pass
        public BindlessTextureId sourceIndex;
        public BindlessTextureId bloomIndex;
        public float threshold;
        public Vector2 uvScale;
        public Vector2 sourceTexel;
        public Vector2 targetSize;
        public float softness;
        public float intensity;
        public float exposure;
        public float compressionStart;
        public float desaturation;
        public int padding0;
    }

    private const int MaxLevels = 6;
    private const int SmallestLevel = 8;

    private readonly Engine engine;
    private readonly Archetype bloomArchetype;
    private readonly Archetype toneMappingArchetype;
    private readonly Material<MaterialData_t> material;
    private readonly Material<MaterialData_t> addMaterial;
    private readonly ITexture?[] levelColors = new ITexture?[MaxLevels];
    private readonly ITexture?[] levels = new ITexture?[MaxLevels];
    private int levelCount;
    private int width;
    private int height;
    private Bloom? bloom;
    private ToneMapping? toneMapping;

    public HdrManager(Engine engine)
    {
        this.engine = engine;
        bloomArchetype = engine.entityManager.NewArchetype().WithComponentData<Bloom>();
        toneMappingArchetype = engine.entityManager.NewArchetype().WithComponentData<ToneMapping>();
        var shader = engine.ShaderManager.LoadShader("internalShaders/hdr.json");
        material = CreateMaterial(shader, BlendAttachmentDescription.Disabled);
        addMaterial = CreateMaterial(shader, new BlendAttachmentDescription(true,
            BlendFactor.One, BlendFactor.One, BlendFunction.Add,
            BlendFactor.Zero, BlendFactor.One, BlendFunction.Add));
    }

    private Material<MaterialData_t> CreateMaterial(ShaderHandle shader, BlendAttachmentDescription blend)
    {
        var pipeline = engine.PipelineManager.CreatePipeline(shader, PrimitiveTopology.TriangleList, new GraphicsPipelineDescription()
        {
            BlendState = new BlendStateDescription(RgbaFloat.Clear, blend),
            DepthStencilState = DepthStencilStateDescription.Disabled,
            RasterizerState = RasterizerStateDescription.CullNone,
        }, false);
        return engine.MaterialManager.CreateMaterial<MaterialData_t>(pipeline);
    }

    private partial struct FindBloom : IJob
    {
        private IChunkDataIterator itr;
        private ComponentDataAccess<Bloom> settings;

        public Bloom? found;

        public void Execute(int start, int end)
        {
            for (int i = start; i < end && !found.HasValue; i++)
            {
                if (settings[i] is { Enabled: true, Intensity: > 0 })
                    found = settings[i];
            }
        }
    }

    private partial struct FindToneMapping : IJob
    {
        private IChunkDataIterator itr;
        private ComponentDataAccess<ToneMapping> settings;

        public ToneMapping? found;

        public void Execute(int start, int end)
        {
            for (int i = start; i < end && !found.HasValue; i++)
            {
                if (settings[i].Enabled)
                    found = settings[i];
            }
        }
    }

    /// <summary>Takes the settings of this frame, true = the scene has to be HDR.</summary>
    public bool Prepare()
    {
        var bloomJob = new FindBloom();
        bloomJob.Run(bloomArchetype);
        bloom = bloomJob.found;
        var toneMappingJob = new FindToneMapping();
        toneMappingJob.Run(toneMappingArchetype);
        toneMapping = toneMappingJob.found;
        if (bloom == null)
            DisposeLevels();
        return bloom.HasValue || toneMapping.HasValue;
    }

    /// <summary>Has to be called outside of a rendering pass.</summary>
    /// <param name="scene">the color of the HDR scene</param>
    /// <param name="target">what gets the picture which a screen can show</param>
    /// <param name="usedWidth">the part of the scene which is in use, it is stretched to the whole target</param>
    /// <param name="usedHeight">the part of the scene which is in use, it is stretched to the whole target</param>
    public void Render(ITexture scene, ITexture target, int usedWidth, int usedHeight)
    {
        var data = new MaterialData_t
        {
            exposure = toneMapping?.Exposure ?? 1,
            compressionStart = toneMapping?.CompressionStart ?? 1,
            desaturation = toneMapping?.Desaturation ?? 0
        };
        var usedPart = new Vector2(usedWidth / (float)scene.Width, usedHeight / (float)scene.Height);

        if (bloom is { } settings)
        {
            EnsureLevels((scene.Width + 1) / 2, (scene.Height + 1) / 2);
            data.threshold = settings.Threshold;
            data.softness = settings.Softness;
            data.uvScale = usedPart;
            Draw(Pass.Bright, scene, levels[0]!, material, ref data);
            data.uvScale = Vector2.One;
            for (int i = 1; i < levelCount; ++i)
                Draw(Pass.Shrink, levelColors[i - 1]!, levels[i]!, material, ref data);
            data.intensity = settings.Spread;
            for (int i = levelCount - 1; i > 0; --i)
                Draw(Pass.Grow, levelColors[i]!, levels[i - 1]!, addMaterial, ref data);

            engine.renderManager.CommandList.Barrier(levelColors[0]!, ResourceUsage.RenderTarget, ResourceUsage.ShaderRead);
            data.bloomIndex = engine.textureManager.GetBindlessIndex(levelColors[0]!);
            data.intensity = settings.Intensity;
        }

        data.uvScale = usedPart;
        Draw(Pass.Resolve, scene, target, material, ref data);
    }

    private void Draw(Pass pass, ITexture source, ITexture target, Material<MaterialData_t> material, ref MaterialData_t data)
    {
        var commandList = engine.renderManager.CommandList;
        commandList.Barrier(source, ResourceUsage.RenderTarget, ResourceUsage.ShaderRead);
        data.pass = (int)pass;
        data.sourceIndex = engine.textureManager.GetBindlessIndex(source);
        data.sourceTexel = new Vector2(1f / source.Width, 1f / source.Height);
        data.targetSize = new Vector2(target.Width, target.Height);
        material.SetMaterialData(ref data);
        engine.renderManager.ActivateRenderTexture(target);
        engine.renderManager.RenderFullscreenPlane(material);
        commandList.EndRenderingPass();
    }

    private void EnsureLevels(int newWidth, int newHeight)
    {
        if (levelCount > 0 && width == newWidth && height == newHeight)
            return;
        DisposeLevels();
        width = newWidth;
        height = newHeight;
        do
        {
            var color = engine.textureManager.CreateTexture(null, Math.Max(1, newWidth), Math.Max(1, newHeight), TextureFormat.R16G16B16A16f);
            engine.textureManager.SetWrapping(color, WrapMode.ClampToEdge);
            levelColors[levelCount] = color;
            levels[levelCount++] = engine.textureManager.CreateColorOnlyRenderTexture(color);
            newWidth /= 2;
            newHeight /= 2;
        } while (levelCount < MaxLevels && Math.Min(newWidth, newHeight) >= SmallestLevel);
    }

    private void DisposeLevels()
    {
        for (int i = 0; i < levelCount; ++i)
        {
            engine.textureManager.DisposeTexture(levels[i]);
            engine.textureManager.DisposeTexture(levelColors[i]);
            levels[i] = levelColors[i] = null;
        }
        levelCount = 0;
    }

    public void Dispose() => DisposeLevels();
}
