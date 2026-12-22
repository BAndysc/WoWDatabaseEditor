using TheEngine.Entities;
using TheMaths;
using WDE.MapRenderer.Managers.Sky;
using WDE.MpqReader.Structures;

namespace WDE.MapRenderer.Managers.Sky
{
    /// <summary>A part of a skybox, in the order it is drawn</summary>
    internal readonly record struct SkyboxBatch(Material Material, int SubMesh, M2Blend Blend, Int4 InstanceData);
}

namespace WDE.MapRenderer.Managers
{
    public partial class MdxManager
    {
        private readonly Dictionary<(M2Blend, bool twoSided), TheEngine.Resources.Pipeline> skyPipelines = new();

        /// <summary>Parts of a model prepared for drawing as the sky: from the farthest to the nearest, everything blended
        /// and without writing the depth. Dispose the materials when it is not needed.</summary>
        internal SkyboxBatch[] CreateSkyboxBatches(MdxInstance model, in M2Skin skin, int boneBase, int colorBase, int textureTransformBase)
        {
            var parts = new List<(int index, float radius)>();
            for (int i = 0; i < model.materials.Length; ++i)
                parts.Add((i, skin.SubMeshes[model.materials[i].submesh].sortRadius));

            var result = new SkyboxBatch[parts.Count];
            int count = 0;
            foreach (var (index, _) in parts
                         .OrderBy(part => IsSolid(model.materials[part.index].batch.blend) ? 0 : 1)
                         .ThenBy(part => IsSolid(model.materials[part.index].batch.blend) ? 0 : model.materials[part.index].batch.priorityPlane)
                         .ThenByDescending(part => part.radius)
                         .ThenBy(part => model.materials[part.index].batch.layer))
            {
                var (source, submesh, batch) = model.materials[index];
                var material = materialManager.CreateMaterial<MdxMaterialData>(GetSkyPipeline(batch.blend, batch.twoSided));
                var data = ((Material<MdxMaterialData>)source).MaterialData; // its textures are kept by the source
                data.flags |= (int)MdxMaterialFlags.Sky;
                material.SetMaterialData(ref data);
                result[count++] = new SkyboxBatch(material, submesh, batch.blend, new Int4(
                    batch.colorIndex < 0 ? -1 : colorBase + batch.colorIndex,
                    batch.textureTransformIndex < 0 ? -1 : textureTransformBase + batch.textureTransformIndex,
                    batch.textureTransformIndex2 < 0 ? -1 : textureTransformBase + batch.textureTransformIndex2,
                    boneBase));
            }
            return result;
        }

        private static bool IsSolid(M2Blend blend) => blend is M2Blend.M2BlendOpaque or M2Blend.M2BlendAlphaKey;

        private TheEngine.Resources.Pipeline GetSkyPipeline(M2Blend blend, bool twoSided)
        {
            if (skyPipelines.TryGetValue((blend, twoSided), out var pipeline))
                return pipeline;

            // skyboxes appear and vanish gradually, solid ones too
            pipeline = CreatePipeline(IsSolid(blend) ? M2Blend.M2BlendAlpha : blend, twoSided, true);
            skyPipelines[(blend, twoSided)] = pipeline;
            return pipeline;
        }
    }
}
