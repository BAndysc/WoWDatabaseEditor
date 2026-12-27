using TheEngine.Components;
using TheEngine.ECS;
using TheMaths;

namespace WDE.MapRenderer.Managers.Entities;

/// <summary>A model whose mesh has its parts several times, each time with fewer triangles (see MdxInstance.simplerLooks)</summary>
public struct ModelDetail : IComponentData
{
    public int Looks;
    public int PartsOfLook;
    /// <summary>What is drawn now: 0 = the model as it is, 1.. = a simpler look</summary>
    public int Look;

    /// <summary>Which look a model of this size has from this distance: from something small nobody sees the triangles
    /// already some yards away.</summary>
    public static int LookFrom(float distance, float size, int looks, float scale)
    {
        float limit = Math.Clamp(size * 8, 40, 300) * scale;
        int look = 0;
        while (look < looks && distance >= limit)
        {
            look++;
            limit *= 2;
        }
        return look;
    }
}

/// <summary>Draws the doodads which are far away with fewer triangles.</summary>
public class ModelDetailSystem
{
    private const float UsualViewDistance = 32;
    // each change makes the renderer order its draws anew, so there is one for many models instead of one for each
    private const float SecondsBetween = 0.25f;

    private readonly IEntityManager entityManager;
    private readonly CameraManager cameraManager;
    private readonly IGameProperties gameProperties;
    private readonly Archetype archetype;
    private float sinceLast;

    public ModelDetailSystem(IEntityManager entityManager, CameraManager cameraManager, IGameProperties gameProperties)
    {
        this.entityManager = entityManager;
        this.cameraManager = cameraManager;
        this.gameProperties = gameProperties;
        archetype = entityManager.NewArchetype()
            .WithComponentData<ModelDetail>()
            .WithComponentData<WorldMeshBounds>()
            .WithComponentData<MeshRenderer>();
    }

    public void Update(float delta)
    {
        sinceLast += delta;
        if (sinceLast < SecondsBetween * 1000)
            return;
        sinceLast = 0;

        var camera = cameraManager.Position;
        float scale = gameProperties.ViewDistanceModifier / UsualViewDistance;
        var chunks = entityManager.ArchetypeIterator(archetype);
        while (chunks.MoveNext())
        {
            var chunk = chunks.Current;
            var details = chunk.DataAccess<ModelDetail>();
            var bounds = chunk.DataAccess<WorldMeshBounds>();
            var renderers = chunk.ArrayDataAccess<MeshRenderer>();
            for (int i = 0; i < chunk.Length; ++i)
            {
                ref var detail = ref details[i];
                var box = bounds[i].box;
                float size = (box.Maximum - box.Minimum).Length();
                float distance = ((box.Minimum + box.Maximum) * 0.5f - camera).Length() - size * 0.5f;
                int look = ModelDetail.LookFrom(distance, size, detail.Looks, scale);
                if (look == detail.Look)
                    continue;
                foreach (ref var renderer in renderers[i])
                    renderer.SubMeshId += (look - detail.Look) * detail.PartsOfLook;
                detail.Look = look;
            }
        }
    }
}
