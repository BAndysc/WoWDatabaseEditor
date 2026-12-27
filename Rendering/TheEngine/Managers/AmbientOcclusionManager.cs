using System.Runtime.InteropServices;
using TheEngine.ECS;
using TheEngine.Entities;
using TheEngine.Handles;
using TheEngine.Interfaces;
using TheEngine.Rendering;
using TheEngine.Resources;
using Veldrid;

namespace TheEngine.Managers;

/// <summary>Draws <see cref="AmbientOcclusion"/>: calculates it from the depth of the opaque scene in half of the
/// resolution (see ambient_occlusion.frag) and multiplies the scene by it.</summary>
internal sealed partial class AmbientOcclusionManager : IDisposable
{
    private enum Pass
    {
        Occlusion,
        BlurHorizontal,
        BlurVertical,
        Apply
    }

    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    private struct MaterialData_t
    {
        public int pass; // Pass
        public BindlessTextureId depthIndex;
        public BindlessTextureId occlusionIndex;
        public float radius;
        public int fullWidth;
        public int fullHeight;
        public int halfWidth;
        public int halfHeight;
        public float intensity;
        public float fadeDistance;
        public int padding0;
        public int padding1;
    }

    private readonly Engine engine;
    private readonly Archetype settingsArchetype;
    private readonly Material<MaterialData_t> calculateMaterial;
    private readonly Material<MaterialData_t> applyMaterial;
    private ITexture? occlusion;
    private ITexture? blurred;
    private int width;
    private int height;

    public AmbientOcclusionManager(Engine engine)
    {
        this.engine = engine;
        settingsArchetype = engine.entityManager.NewArchetype().WithComponentData<AmbientOcclusion>();
        var shader = engine.ShaderManager.LoadShader("internalShaders/ambient_occlusion.json");
        calculateMaterial = CreateMaterial(shader, BlendAttachmentDescription.Disabled);
        applyMaterial = CreateMaterial(shader, new BlendAttachmentDescription(true,
            BlendFactor.Zero, BlendFactor.SourceColor, BlendFunction.Add,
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

    private partial struct FindSettings : IJob
    {
        private IChunkDataIterator itr;
        private ComponentDataAccess<AmbientOcclusion> settings;

        public bool any;
        public AmbientOcclusion found;

        public void Execute(int start, int end)
        {
            for (int i = start; i < end && !any; i++)
            {
                found = settings[i];
                any = found.Enabled && found.Intensity > 0 && found.Radius > 0;
            }
        }
    }

    /// <summary>The occlusion of this frame, null when there is none.</summary>
    public ITexture? Result { get; private set; }

    /// <summary>Has to be called outside of a rendering pass, with the scene buffer of the main camera.</summary>
    /// <param name="scene">the color of the opaque scene, without the depth</param>
    /// <param name="depth">the depth of the same scene</param>
    /// <param name="usedWidth">the part of the textures which is in use</param>
    /// <param name="usedHeight">the part of the textures which is in use</param>
    public void Render(ITexture scene, ITexture depth, int usedWidth, int usedHeight)
    {
        Result = null;
        var job = new FindSettings();
        job.Run(settingsArchetype);
        if (!job.any)
            return;

        EnsureTextures((scene.Width + 1) / 2, (scene.Height + 1) / 2);

        var data = new MaterialData_t
        {
            depthIndex = engine.textureManager.GetBindlessIndex(depth),
            radius = job.found.Radius,
            intensity = job.found.Intensity,
            fadeDistance = job.found.FadeDistance,
            fullWidth = usedWidth,
            fullHeight = usedHeight,
            halfWidth = (usedWidth + 1) / 2,
            halfHeight = (usedHeight + 1) / 2
        };

        engine.renderManager.CommandList.Barrier(depth, ResourceUsage.RenderTarget, ResourceUsage.ShaderRead);
        Draw(Pass.Occlusion, null, occlusion!, calculateMaterial, ref data);
        Draw(Pass.BlurHorizontal, occlusion, blurred!, calculateMaterial, ref data);
        Draw(Pass.BlurVertical, blurred, occlusion!, calculateMaterial, ref data);
        Draw(Pass.Apply, occlusion, scene, applyMaterial, ref data);
        Result = occlusion;
    }

    private void Draw(Pass pass, ITexture? source, ITexture target, Material<MaterialData_t> material, ref MaterialData_t data)
    {
        var commandList = engine.renderManager.CommandList;
        if (source != null)
        {
            commandList.Barrier(source, ResourceUsage.RenderTarget, ResourceUsage.ShaderRead);
            data.occlusionIndex = engine.textureManager.GetBindlessIndex(source);
        }
        data.pass = (int)pass;
        material.SetMaterialData(ref data);
        engine.renderManager.ActivateRenderTexture(target);
        engine.renderManager.RenderFullscreenPlane(material);
        commandList.EndRenderingPass();
    }

    private void EnsureTextures(int newWidth, int newHeight)
    {
        if (occlusion != null && width == newWidth && height == newHeight)
            return;
        Dispose();
        width = newWidth;
        height = newHeight;
        occlusion = engine.textureManager.CreateRenderTexture(width, height);
        blurred = engine.textureManager.CreateRenderTexture(width, height);
    }

    public void Dispose()
    {
        engine.textureManager.DisposeTexture(occlusion);
        engine.textureManager.DisposeTexture(blurred);
        occlusion = blurred = Result = null;
    }
}
