using TheEngine.Components;
using TheEngine.ECS;
using TheEngine.Entities;
using TheEngine.Structures;
using TheMaths;
using WDE.MapRenderer.Managers.Effects;
using WDE.MpqReader.Structures;

namespace WDE.MapRenderer.Managers.Entities;

/// <summary>
/// A spell effect model (SpellVisualEffectName) in the world: its mesh, if it has one, plus its particle
/// and ribbon emitters. Unlike creatures and gameobjects a model with emitters only is fine here.
/// Instances are meant to be pooled: <see cref="Restart"/> makes a used one fresh again.
/// </summary>
public sealed class SpellEffectInstance : WorldObjectInstance
{
    private readonly FileId path;
    private M2AnimationComponentData? animation;
    private M2EffectInstance? effects;
    private bool disposed;
    private bool visible = true;

    public FileId Path => path;
    public bool IsLoaded => objectEntity != Entity.Empty;
    /// <summary>The model is missing or has nothing to show.</summary>
    public bool LoadFailed { get; private set; }
    public M2? Model => animation?.Model;
    public bool HasMesh { get; private set; }
    public M2AnimationComponentData? Animation => animation;

    /// <summary>Length of the model's first animation in ms (0 = none): how long a one shot effect plays.</summary>
    public float DurationMs => animation != null && animation.Model.sequences.Length > 0 ? animation.Model.sequences[0].duration : 0;

    /// <summary>true while particles or trails of this effect are still alive.</summary>
    public bool HasLiveParticles => effects != null && effects.IsAlive;

    public SpellEffectInstance(IGameContext gameContext, FileId path, RenderLayer renderLayer) : base(gameContext, renderLayer)
    {
        this.path = path;
    }

    public async ValueTask Load()
    {
        var mdxManager = gameContext.MdxManager;
        var file = await mdxManager.LoadM2File(path);
        if (disposed)
            return;
        if (file == null)
        {
            LoadFailed = true;
            return;
        }

        var (model, skin) = file.Value;
        MdxManager.MdxInstance? mesh = null;
        if (skin.Batches.Length > 0 && skin.Vertices.Length > 0)
        {
            mesh = await mdxManager.LoadM2Mesh(path);
            if (disposed)
                return;
        }
        if (mesh == null && model.particle_emitters.Length == 0 && model.ribbon_emitters.Length == 0)
        {
            LoadFailed = true;
            return;
        }

        var entityManager = gameContext.EntityManager;
        var archetypes = gameContext.Archetypes;
        objectEntity = entityManager.CreateEntity(mesh != null ? archetypes.AnimatedWorldObjectArchetype : archetypes.WorldObjectArchetype, "Spell effect"u8);
        objectEntity.SetTRS(entityManager, Vector3.Zero, Quaternion.Identity, Vector3.One);
        objectEntity.SetDirtyPosition(entityManager);
        objectEntity.SetRenderLayer(entityManager, renderLayer);

        animation = new M2AnimationComponentData(model)
        {
            SetNewAnimation = 0,
            _boneCache = AnimationSystem.IdentityMatrix(model.bones.Length).ToArray(),
            _colorCache = AnimationSystem.IdentityColors(model).ToArray(),
            _texTransformCache = AnimationSystem.IdentityMatrix(model.texture_transforms.Length + 1).ToArray(),
        };
        if (mesh != null)
        {
            mdxInstances.Add(mesh);
            HasMesh = true;
            var (boneBase, colorBase, texBase) = gameContext.AnimationSystem.AllocateAnimationSlots(model);
            animation.BoneBase = boneBase;
            animation.ColorBase = colorBase;
            animation.TexTransformBase = texBase;
            OwnAnimation(animation);
            entityManager.SetManagedComponent(objectEntity, animation);
            entityManager.SetManagedComponent(objectEntity, new MdxRenderer(mesh) { Owner = objectEntity });
            foreach (var material in mesh.materials)
            {
                objectEntity.SetRenderer(entityManager, mesh.mesh, material.submesh, OwnMaterial(material.material),
                    new Int4(
                        material.batch.colorIndex < 0 ? -1 : colorBase + material.batch.colorIndex,
                        material.batch.textureTransformIndex < 0 ? -1 : texBase + material.batch.textureTransformIndex,
                        material.batch.textureTransformIndex2 < 0 ? -1 : texBase + material.batch.textureTransformIndex2,
                        boneBase));
            }
        }

        effects = AttachEffects(objectEntity, animation);
        // without a mesh the entity is not in the animation system: the effects manager ticks the bones
        if (effects != null && mesh == null)
            effects.ManualAnimation = true;
        if (!visible)
            objectEntity.SetForceDisabledRendering(entityManager, true);
        if (effects != null)
            effects.Emitting = emitting;
    }

    private bool emitting = true;

    /// <summary>false = stop emitting, live particles and trails play out.</summary>
    public bool Emitting
    {
        set
        {
            emitting = value;
            if (effects != null)
                effects.Emitting = value;
        }
    }

    /// <summary>Shows or hides the whole effect; hiding also drops its live particles.</summary>
    public bool Visible
    {
        get => visible;
        set
        {
            if (visible == value)
                return;
            visible = value;
            if (objectEntity != Entity.Empty)
                objectEntity.SetForceDisabledRendering(gameContext.EntityManager, !value);
            if (!value)
                ClearEffects();
        }
    }

    /// <summary>Back to the start of the animation with nothing alive, for reuse from a pool.</summary>
    public void Restart()
    {
        ClearEffects();
        Emitting = true;
        if (animation != null)
        {
            animation._time = 0;
            animation._globalTime = 0;
        }
    }

    public void SetTransform(in Matrix matrix)
    {
        if (objectEntity == Entity.Empty)
            return;
        gameContext.EntityManager.GetComponent<LocalToWorld>(objectEntity).Matrix = matrix;
        objectEntity.SetDirtyPosition(gameContext.EntityManager);
    }

    public override void Dispose()
    {
        if (disposed)
            return;
        disposed = true;
        DetachEffects();
        effects = null;
        animation = null;
        if (objectEntity == Entity.Empty)
            return;
        gameContext.EntityManager.DestroyEntity(objectEntity);
        objectEntity = Entity.Empty;
        DisposeOwnedMaterials();
        FreeOwnedAnimations();
    }
}
