using System.Runtime.InteropServices;
using TheEngine.Resources;
using TheEngine;
using TheEngine.Components;
using TheEngine.ECS;
using TheEngine.Entities;
using TheEngine.Handles;
using TheEngine.Interfaces;
using TheEngine.Utils;
using TheMaths;
using Veldrid;
using WDE.MapRenderer.Managers;
using WDE.Module.Attributes;

namespace WDE.MapRenderer.Utils;

[AutoRegister]
public class HighlightPostProcess : IPostProcess, System.IDisposable
{
    private readonly Engine engine;
    private readonly ReplacementMaterials[] replacementMaterialM2 = new ReplacementMaterials[(int)FaceCullMode.None + 1];
    private readonly ReplacementMaterials[] replacementMaterialWmo = new ReplacementMaterials[(int)FaceCullMode.None + 1];
    private Material<OutlineMaterialData_t> outlineMaterial = null!;

    private ScreenRenderTexture RT;
    private ScreenRenderTexture RT_downscaled;

    private Vector4 outlineColorVec;

    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    private struct OutlineMaterialData_t
    {
        public Vector4 outlineColor;
        public BindlessTextureId outlineTexIndex;          // bindless index of the blurred outline RT
        public BindlessTextureId outlineTexUnBlurredIndex; // bindless index of the sharp outline RT
        public BindlessTextureId mainTexIndex;             // bindless index of the scene image being post-processed
        public int padding0;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    public struct ReplacementMaterialData_t
    {
        public Vector4 mesh_color;
        public float alphaTest;
        public BindlessTextureId texture1Index;
        public int padding1;
        public int padding2;
    };

    /// <summary>A material for every part which is drawn in a frame. The GPU gets the data of materials once in a frame:
    /// if the parts shared a material, all of them would be cut out by the texture of the last one.</summary>
    private sealed class ReplacementMaterials
    {
        private readonly Engine engine;
        private readonly TheEngine.Resources.Pipeline pipeline;
        private readonly List<Material<ReplacementMaterialData_t>> materials = new();
        private int used;

        public ReplacementMaterials(Engine engine, TheEngine.Resources.Pipeline pipeline)
        {
            this.engine = engine;
            this.pipeline = pipeline;
        }

        public void StartFrame() => used = 0;

        public Material<ReplacementMaterialData_t> Get(ref ReplacementMaterialData_t data)
        {
            if (used == materials.Count)
                materials.Add(engine.MaterialManager.CreateMaterial<ReplacementMaterialData_t>(pipeline));
            var material = materials[used++];
            ref readonly var current = ref material.MaterialData;
            // the same parts are drawn frame after frame: there is nothing to upload
            if (current.mesh_color != data.mesh_color || current.alphaTest != data.alphaTest || !current.texture1Index.Equals(data.texture1Index))
                material.SetMaterialData(ref data);
            return material;
        }
    }

    public HighlightPostProcess(Engine engine, Color outlineColor)
    {
        this.engine = engine;

        var m2ReplacementShader = engine.ShaderManager.LoadShader("data/unlit_flat_m2.json");
        var wmoReplacementShader = engine.ShaderManager.LoadShader("data/unlit_flat_wmo.json");
        var outlineShader = engine.ShaderManager.LoadShader("data/outline.json");
        var blitDownscaleShader = engine.ShaderManager.LoadShader("internalShaders/blit.json");

        foreach (var cullMode in new[] { FaceCullMode.Back, FaceCullMode.Front, FaceCullMode.None })
        {
            var m2Pipeline = this.engine.PipelineManager.CreatePipeline(m2ReplacementShader, PrimitiveTopology.TriangleList, new GraphicsPipelineDescription()
            {
                BlendState = BlendStateDescription.SingleOverrideBlend,
                DepthStencilState = DepthStencilStateDescription.DepthOnlyLessEqual,
                RasterizerState = new RasterizerStateDescription()
                {
                    CullMode = cullMode,
                    DepthClipEnabled = true
                },
            }, false);

            var wmoPipeline = this.engine.PipelineManager.CreatePipeline(wmoReplacementShader, PrimitiveTopology.TriangleList, new GraphicsPipelineDescription()
            {
                BlendState = BlendStateDescription.SingleOverrideBlend,
                DepthStencilState = DepthStencilStateDescription.DepthOnlyLessEqual,
                RasterizerState = new RasterizerStateDescription()
                {
                    CullMode = cullMode,
                    DepthClipEnabled = true
                }
            }, false);

            replacementMaterialM2[(int)cullMode] = new ReplacementMaterials(engine, m2Pipeline);
            replacementMaterialWmo[(int)cullMode] = new ReplacementMaterials(engine, wmoPipeline);
        }

        var outlinePipeline = this.engine.PipelineManager.CreatePipeline(outlineShader, PrimitiveTopology.TriangleList, new GraphicsPipelineDescription()
        {
            BlendState = BlendStateDescription.SingleDisabled,
            DepthStencilState = DepthStencilStateDescription.Disabled, // DepthCompare.Always;
            RasterizerState = RasterizerStateDescription.CullNone,
        }, false);

        var blitDownscaledPipeline = this.engine.PipelineManager.CreatePipeline(blitDownscaleShader, PrimitiveTopology.TriangleList, new GraphicsPipelineDescription()
        {
            BlendState = BlendStateDescription.SingleDisabled,
            DepthStencilState = DepthStencilStateDescription.Disabled,
            RasterizerState = RasterizerStateDescription.CullNone,
        }, false);

        outlineMaterial = engine.MaterialManager.CreateMaterial<OutlineMaterialData_t>(outlinePipeline);
        outlineColorVec = outlineColor.ToVector4(); // the three texture indices are filled per frame in RenderPostprocess

        RT = new ScreenRenderTexture(engine);
        RT_downscaled = new ScreenRenderTexture(engine, 0.25f);
    }

    public void Render(List<Entity?> renderers)
    {
        RT.Update();
        RT_downscaled.Update();
        foreach (var materials in replacementMaterialM2)
            materials.StartFrame();
        foreach (var materials in replacementMaterialWmo)
            materials.StartFrame();
        var entityManager = engine.EntityManager;
        engine.RenderManager.ActivateRenderTexture(RT.Texure, Color4.TransparentBlack);

        foreach (var maybeEntity in renderers)
        {
            if (maybeEntity is not { } entity)
                continue;
            RenderRecursive(entityManager, entity);
        }

        // through the render manager, so the blit is recorded in order with the draws above
        // (the texture-manager blit executes immediately and would copy last frame's content)
        engine.RenderManager.BlitRenderTextures(RT.Texure, RT_downscaled.Texure);
        engine.RenderManager.ActivateDefaultRenderTexture();
    }

    // Draws the entity's own mesh renderers, then the whole hierarchy below it (Relationship
    // component): mounts, item attachments etc. are child entities with their own renderers
    // and must glow together with the selected object.
    private void RenderRecursive(IEntityManager entityManager, Entity entity)
    {
        RenderEntityRenderers(entityManager, entity);
        var relationship = entityManager.GetComponent<Relationship>(entity);
        for (var child = relationship.FirstChild; child != Entity.Empty;
             child = entityManager.GetComponent<Relationship>(child).NextSibling)
            RenderRecursive(entityManager, child);
    }

    private void RenderEntityRenderers(IEntityManager entityManager, Entity entity)
    {
        // empty when the entity has no MeshRenderer array at all (text labels, group nodes, ...)
        var renderers_ = entityManager.GetArrayComponents<MeshRenderer>(entity);
        if (renderers_.Length == 0)
            return;

        var localToWorld = entityManager.GetComponent<LocalToWorld>(entity);
        for (int j = 0; j < renderers_.Length; ++j)
        {
            ref var renderer = ref renderers_[j];
            if (renderer.Hidden) // inactive geosets aren't on screen, so they must not glow either
                continue;
            var oldMaterial = engine.MaterialManager.GetMaterialByHandle(renderer.MaterialHandle);
            var oldCullMode = oldMaterial.Pipeline.Description.RasterizerState.CullMode;

            ReplacementMaterials materials;
            ReplacementMaterialData_t replacementData = default;
            replacementData.mesh_color = new Vector4(1, 0, 0, 1);
            if (oldMaterial is Material<WmoManager.WmoMaterialData> wmoMaterial)
            {
                materials = replacementMaterialWmo[(int)oldCullMode];
                replacementData.alphaTest = wmoMaterial.MaterialData.alphaTest;
                // texture1 is sampled bindlessly; copy the slot index straight from the source material.
                replacementData.texture1Index = wmoMaterial.MaterialData.texture1Index;
            }
            else if (oldMaterial is Material<MdxManager.MdxMaterialData> m2Material)
            {
                materials = replacementMaterialM2[(int)oldCullMode];
                replacementData.alphaTest = m2Material.MaterialData.alphaTest;
                // texture1 is sampled bindlessly; copy the slot index straight from the source material.
                replacementData.texture1Index = m2Material.MaterialData.texture1Index;
            }
            else
                continue; // a child with a foreign material type (water, decals, ...) - just skip it

            // of a solid part everything is seen, whatever the alpha of its texture
            if (oldMaterial.Pipeline.Solid)
                replacementData.alphaTest = 0;
            var material = materials.Get(ref replacementData);

            engine.RenderManager.Render(renderer.MeshHandle, material.Handle, ShaderPassType.Forward, renderer.SubMeshId, localToWorld.Matrix, localToWorld.Inverse, instanceInt: renderer.InstanceData);
        }
    }

    public void RenderPostprocess(IRenderManager context, ITexture currentImage)
    {
        // RT / RT_downscaled are left in ShaderRead by BlitRenderTextures (see Render), currentImage
        // is barriered to ShaderRead by the postprocess loop - so all three are safe to sample bindlessly.
        OutlineMaterialData_t data = new()
        {
            outlineColor = outlineColorVec,
            outlineTexIndex = engine.TextureManager.GetBindlessIndex(RT_downscaled.Texure),
            outlineTexUnBlurredIndex = engine.TextureManager.GetBindlessIndex(RT.Texure),
            mainTexIndex = engine.TextureManager.GetBindlessIndex(currentImage),
        };
        outlineMaterial.SetMaterialData(ref data);
        context.RenderFullscreenPlane(outlineMaterial);
    }

    public void Dispose()
    {
        RT.Dispose();
        RT_downscaled.Dispose();
    }
}