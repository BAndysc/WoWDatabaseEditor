using System.Runtime.InteropServices;
using TheEngine.ECS;
using TheEngine.Entities;
using TheEngine.Handles;
using TheEngine.Interfaces;
using TheEngine.Resources;
using Veldrid;

namespace TheEngine.Managers;

/// <summary>Draws <see cref="AntiAliasing"/>, the last postprocess (see anti_aliasing.frag).</summary>
internal sealed partial class AntiAliasingManager : IPostProcess
{
    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    private struct MaterialData_t
    {
        public BindlessTextureId sceneIndex;
        public float edgeThreshold;
        public float subpixel;
        public int padding0;
    }

    private readonly Engine engine;
    private readonly Archetype settingsArchetype;
    private readonly Material<MaterialData_t> material;
    private AntiAliasing settings;

    public AntiAliasingManager(Engine engine)
    {
        this.engine = engine;
        settingsArchetype = engine.entityManager.NewArchetype().WithComponentData<AntiAliasing>();
        var shader = engine.ShaderManager.LoadShader("internalShaders/anti_aliasing.json");
        var pipeline = engine.PipelineManager.CreatePipeline(shader, PrimitiveTopology.TriangleList, new GraphicsPipelineDescription()
        {
            BlendState = BlendStateDescription.SingleDisabled,
            DepthStencilState = DepthStencilStateDescription.Disabled,
            RasterizerState = RasterizerStateDescription.CullNone,
        }, false);
        material = engine.MaterialManager.CreateMaterial<MaterialData_t>(pipeline);
    }

    private partial struct FindSettings : IJob
    {
        private IChunkDataIterator itr;
        private ComponentDataAccess<AntiAliasing> settings;

        public bool any;
        public AntiAliasing found;

        public void Execute(int start, int end)
        {
            for (int i = start; i < end && !any; i++)
            {
                found = settings[i];
                any = found.Enabled;
            }
        }
    }

    /// <summary>Takes the settings of this frame, false = there is nothing to draw.</summary>
    public bool Prepare()
    {
        var job = new FindSettings();
        job.Run(settingsArchetype);
        settings = job.found;
        return job.any;
    }

    public void RenderPostprocess(IRenderManager context, ITexture currentImage)
    {
        var data = new MaterialData_t
        {
            sceneIndex = engine.textureManager.GetBindlessIndex(currentImage),
            edgeThreshold = settings.EdgeThreshold,
            subpixel = settings.Subpixel
        };
        material.SetMaterialData(ref data);
        context.RenderFullscreenPlane(material);
    }
}
