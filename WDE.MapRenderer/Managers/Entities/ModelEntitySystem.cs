using TheEngine.Components;
using TheEngine.ECS;
using TheEngine.Entities;
using TheEngine.Managers;
using TheEngine.Structures;
using TheMaths;
using WDE.MapRenderer.Managers.Effects;
using WDE.MpqReader.Structures;

namespace WDE.MapRenderer.Managers.Entities;

/// <summary>Puts models on entities, and shows, hides or fades an entity with everything attached to it.</summary>
public sealed class ModelEntitySystem
{
    private readonly IGameContext gameContext;
    private readonly IEntityManager entityManager;

    public ModelEntitySystem(IGameContext gameContext, IEntityManager entityManager)
    {
        this.gameContext = gameContext;
        this.entityManager = entityManager;
    }

    /// <summary>An animation in its default pose, without a place in the global buffers.</summary>
    public static M2AnimationComponentData CreateAnimation(M2 model, M2AnimationComponentData? attachedTo = null, M2AttachmentType? attachment = null)
    {
        return new M2AnimationComponentData(model, attachedTo, attachment)
        {
            SetNewAnimation = 0,
            _boneCache = AnimationSystem.IdentityMatrix(model.bones.Length).ToArray(),
            _colorCache = AnimationSystem.IdentityColors(model).ToArray(),
            _texTransformCache = AnimationSystem.IdentityMatrix(model.texture_transforms.Length + 1).ToArray(),
        };
    }

    /// <summary>Gives the entity an animated model with its particles.</summary>
    /// <param name="hideInactiveParts">for models with parts to choose from, e.g. haircuts</param>
    /// <param name="entity">what gets the model</param>
    /// <param name="instance">the model</param>
    /// <param name="attachedTo">set = the model hangs on a bone of this one and moves with it</param>
    /// <param name="attachment">where on that model it hangs</param>
    /// <param name="withoutMesh">it only carries others: it moves, but nothing of itself is drawn</param>
    public M2AnimationComponentData AddModel(Entity entity, MdxManager.MdxInstance instance,
        M2AnimationComponentData? attachedTo = null, M2AttachmentType? attachment = null, bool hideInactiveParts = false, bool withoutMesh = false)
    {
        var animation = CreateAnimation(instance.model, attachedTo, attachment);
        (animation.BoneBase, animation.ColorBase, animation.TexTransformBase) = gameContext.AnimationSystem.AllocateAnimationSlots(instance.model);

        var resources = new ModelResources(gameContext, instance, animation);
        var renderer = new MdxRenderer(instance) { Owner = entity };
        entityManager.SetManagedComponent(entity, animation);
        entityManager.SetManagedComponent(entity, resources);
        entityManager.SetManagedComponent(entity, renderer);

        foreach (var (material, submesh, batch) in withoutMesh ? [] : instance.materials)
        {
            var instanceData = new Int4(
                batch.colorIndex < 0 ? -1 : animation.ColorBase + batch.colorIndex,
                batch.textureTransformIndex < 0 ? -1 : animation.TexTransformBase + batch.textureTransformIndex,
                batch.textureTransformIndex2 < 0 ? -1 : animation.TexTransformBase + batch.textureTransformIndex2,
                animation.BoneBase);
            var rendererIndex = entity.SetRenderer(entityManager, instance.mesh, submesh, Own(resources, material), instanceData,
                hidden: batch.groundPicture.HasValue || hideInactiveParts && !batch.activeByDefault);
            if (batch.groundPicture.HasValue)
                gameContext.GroundPictures.Add(entity, in batch);
            else
                renderer.Geosets.Add((batch.geoset, rendererIndex));
        }

        gameContext.EffectsManager.Attach(entity, animation);
        return animation;
    }

    /// <summary>Gives the entity a building as its model.</summary>
    public void AddModel(Entity entity, WmoManager.WmoInstance instance)
    {
        var resources = new ModelResources(gameContext, instance, null);
        entityManager.SetManagedComponent(entity, resources);
        foreach (var (mesh, materials) in instance.meshes)
        {
            for (var index = 0; index < materials.Length; index++)
                entity.SetRenderer(entityManager, mesh, index, Own(resources, materials[index]));
        }
    }

    /// <summary>A model which goes along with the owner. It is destroyed together with it.</summary>
    public (Entity Entity, M2AnimationComponentData Animation) CreateAttached(Entity owner, string name, MdxManager.MdxInstance instance,
        M2AnimationComponentData? attachedTo, M2AttachmentType? attachment)
    {
        var entity = entityManager.CreateEntity(gameContext.Archetypes.AttachmentArchetype, name);
        entityManager.SetParent(entity, owner);
        entity.SetCopyParentTransform(entityManager, owner);
        entity.SetDirtyPosition(entityManager);
        entityManager.GetComponent<RenderEnabledBit>(entity).Layer = entityManager.GetComponent<RenderEnabledBit>(owner).Layer;
        var animation = AddModel(entity, instance, attachedTo, attachment);
        entity.SetForceDisabledRendering(entityManager, !IsVisible(owner));
        return (entity, animation);
    }

    private Material Own(ModelResources resources, Material shared)
    {
        Material clone;
        if (shared is Material<MdxManager.MdxMaterialData> m2)
            clone = gameContext.Engine.MaterialManager.CloneMaterial(m2);
        else if (shared is Material<WmoManager.WmoMaterialData> wmo)
            clone = gameContext.Engine.MaterialManager.CloneMaterial(wmo);
        else
            return shared;
        clone.CanBeCutOut = true; // objects fade and become see-through, unlike what they are clones of
        resources.Materials.Add(clone);
        return clone;
    }

    public bool IsVisible(Entity entity) => !entityManager.GetComponent<RenderEnabledBit>(entity).IsForceDisabled();

    /// <summary>Shows or hides the object with its texts and everything attached to it.</summary>
    public void SetVisible(Entity entity, bool visible)
    {
        if (entityManager.HasManagedComponent<ModelResources>(entity))
        {
            // null: an object which has nothing to draw
            visible &= entityManager.GetManagedComponent<ModelResources>(entity)?.Hidden != true;
            entity.SetForceDisabledRendering(entityManager, !visible);
        }
        else if (entityManager.HasComponent<UIManager.DrawTextData>(entity))
            entity.SetDisabledObject(entityManager, !visible);

        for (var child = FirstChild(entity); child != Entity.Empty; child = NextSibling(child))
            SetVisible(child, visible);
    }

    /// <summary>Hides a part of an object, no matter whether the object is visible.</summary>
    public void SetPartHidden(Entity part, bool hidden)
    {
        entityManager.GetManagedComponent<ModelResources>(part).Hidden = hidden;
        SetVisible(part, IsVisible(entityManager.GetComponent<Relationship>(part).Parent));
    }

    /// <summary>The dithered "half transparent" look (pending-delete spawns, placement phantoms).</summary>
    public void SetTranslucent(Entity entity, bool translucent)
    {
        if (entityManager.HasManagedComponent<ModelResources>(entity) && entityManager.GetManagedComponent<ModelResources>(entity) is { } resources)
        {
            foreach (var material in resources.Materials)
            {
                if (material is Material<MdxManager.MdxMaterialData> m2)
                {
                    var data = m2.MaterialData;
                    data.translucent = translucent ? 1 : 0;
                    m2.SetMaterialData(ref data);
                }
                else if (material is Material<WmoManager.WmoMaterialData> wmo)
                {
                    var data = wmo.MaterialData;
                    data.translucent = translucent ? 1 : 0;
                    wmo.SetMaterialData(ref data);
                }
            }
        }
        for (var child = FirstChild(entity); child != Entity.Empty; child = NextSibling(child))
            SetTranslucent(child, translucent);
    }

    /// <summary>Fades the object with everything attached to it, 0 = not seen at all. What has no animation at all
    /// (a building) can't fade.</summary>
    public void SetOpacity(Entity entity, float opacity)
    {
        if (entityManager.HasManagedComponent<M2AnimationComponentData>(entity) &&
            entityManager.GetManagedComponent<M2AnimationComponentData>(entity) is { } animation && animation.Opacity != opacity)
        {
            animation.Opacity = opacity;
            animation._posed = false; // also far away, where the pose is computed seldom or never
        }
        for (var child = FirstChild(entity); child != Entity.Empty; child = NextSibling(child))
            SetOpacity(child, opacity);
    }

    /// <summary>Drops live particles and trails of the object (it jumped to another place or time).</summary>
    public void ClearEffects(Entity entity)
    {
        if (entityManager.HasManagedComponent<M2EffectInstance>(entity))
            entityManager.GetManagedComponent<M2EffectInstance>(entity).Clear();
        for (var child = FirstChild(entity); child != Entity.Empty; child = NextSibling(child))
            ClearEffects(child);
    }

    private Entity FirstChild(Entity entity) => entityManager.GetComponent<Relationship>(entity).FirstChild;

    private Entity NextSibling(Entity entity) => entityManager.GetComponent<Relationship>(entity).NextSibling;
}
