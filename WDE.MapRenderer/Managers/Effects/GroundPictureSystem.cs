using Hexa.NET.ImGui;
using TheEngine.Components;
using TheEngine.ECS;
using TheEngine.Entities;
using TheEngine.Utils;
using TheMaths;
using WDE.MapRenderer.Managers.Entities;
using WDE.MpqReader.Structures;

namespace WDE.MapRenderer.Managers.Effects;

/// <summary>A part of the parent's model which is painted on the ground, the entity is also a <see cref="Decal"/>.</summary>
public struct GroundPicture : IComponentData
{
    public GroundPictureShape Shape;
    /// <summary>In the caches of the parent's animation, -1 = none</summary>
    public int ColorIndex;
    public int TextureTransformIndex;
}

/// <summary>Moves and animates the decals of the models together with the models.</summary>
public sealed partial class GroundPictureSystem
{
    // yards above and below the picture
    private const float Reach = 2;

    private readonly IEntityManager entityManager;
    private readonly Archetype archetype;

    public GroundPictureSystem(IEntityManager entityManager, EntityInspector entityInspector)
    {
        this.entityManager = entityManager;
        archetype = entityManager.NewArchetype()
            .WithComponentData<LocalToWorld>()
            .WithComponentData<Decal>()
            .WithComponentData<GroundPicture>();
        entityInspector.RegisterInspectorDrawer(new GroundPictureInspector());
    }

    internal void Add(Entity model, in MdxBatchData batch)
    {
        if (batch.groundPicture is not { } shape || batch.groundTexture == null)
            return;
        var entity = entityManager.CreateEntity(archetype, "Ground picture"u8);
        entityManager.SetParent(entity, model);
        entityManager.GetComponent<LocalToWorld>(entity).Matrix = Matrix.Identity;
        entityManager.GetComponent<GroundPicture>(entity) = new GroundPicture
        {
            Shape = shape,
            ColorIndex = batch.colorIndex,
            TextureTransformIndex = batch.textureTransformIndex
        };
        ref var decal = ref entityManager.GetComponent<Decal>(entity);
        decal.Disabled = true; // until the first update
        decal.Albedo = batch.groundTexture;
        decal.Blend = batch.blend switch
        {
            M2Blend.M2BlendNoAlphaAdd or M2Blend.M2BlendAdd or M2Blend.M2BlendBlendAdd => DecalBlend.Add,
            M2Blend.M2BlendMod => DecalBlend.Multiply,
            M2Blend.M2BlendMod2X => DecalBlend.Multiply2X,
            _ => DecalBlend.Alpha
        };
        decal.Unlit = batch.unlit;
        decal.SkipModels = true; // it doesn't paint the ones who stand on it
        decal.ClampU = shape.ClampU;
        decal.ClampV = shape.ClampV;
    }

    public void Update()
    {
        var job = new UpdateJob { entityManager = entityManager };
        job.Run(archetype);
    }

    private partial struct UpdateJob : IJob
    {
        private IChunkDataIterator itr;
        private ComponentDataAccess<GroundPicture> pictures;
        private ComponentDataAccess<Relationship> relationships;
        private ComponentDataAccess<LocalToWorld> transforms;
        private ComponentDataAccess<Decal> decals;

        public IEntityManager entityManager;

        public void Execute(int start, int end)
        {
            for (int i = start; i < end; ++i)
            {
                ref readonly var picture = ref pictures[i];
                ref var decal = ref decals[i];
                var model = relationships[i].Parent;
                decal.Disabled = true;
                if (model == Entity.Empty || entityManager.GetComponent<RenderEnabledBit>(model).IsForceDisabled())
                    continue;

                var animation = entityManager.GetManagedComponent<M2AnimationComponentData>(model);
                if (animation._boneCache is not { } bones || picture.Shape.Bone >= bones.Length)
                    continue;
                var color = Get(animation._colorCache, picture.ColorIndex, Vector4.One);
                if (color.W <= 0.001f)
                    continue;
                if (!picture.Shape.TryGetBox(bones[picture.Shape.Bone] * entityManager.GetComponent<LocalToWorld>(model).Matrix, Reach, out var box))
                    continue;

                transforms[i].Matrix = box;
                (decal.U, decal.V) = picture.Shape.Animate(Get(animation._texTransformCache, picture.TextureTransformIndex, Matrix.Identity));
                decal.Color = color;
                decal.Disabled = false;
            }
        }

        private static T Get<T>(T[]? values, int index, T none) => values != null && index >= 0 && index < values.Length ? values[index] : none;
    }
}

public sealed class GroundPictureInspector : IRefInspectorDrawer<GroundPicture>
{
    public void Draw(Entity entity, ref GroundPicture component)
    {
        ImGui.TextUnformatted($"Bone: {component.Shape.Bone}");
        ImGui.TextUnformatted($"Size: {component.Shape.HalfSize.X * 2:0.0} x {component.Shape.HalfSize.Y * 2:0.0}");
    }
}
