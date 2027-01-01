using TheEngine.Components;
using TheEngine.ECS;
using TheEngine.Entities;
using TheEngine.Structures;
using TheMaths;
using WDE.MapRenderer.Managers.Effects;
using WDE.MpqReader.Structures;

namespace WDE.MapRenderer.Managers.Entities;

/// <summary>On the entity of a spell effect: it is kept below the unit on which it plays, but it is no part of that one.</summary>
public struct SpellEffectTag : IComponentData;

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

    private readonly uint texture;

    /// <param name="texture">the file of the texture which the model leaves to who shows it, 0 = none</param>
    public SpellEffectInstance(IGameContext gameContext, FileId path, RenderLayer renderLayer, uint texture = 0) : base(gameContext, renderLayer)
    {
        this.path = path;
        this.texture = texture;
    }

    /// <summary>What tells one kind of these from another: used ones of the same kind can stand in for each other</summary>
    public static string KindOf(FileId path, uint texture) => texture == 0 ? path.ToString() : path + ":" + texture;
    public RenderLayer Layer => renderLayer;
    public string Kind => KindOf(path, texture);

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
            mesh = texture != 0 ? await mdxManager.LoadM2Mesh(path, texture) : await mdxManager.LoadM2Mesh(path);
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
        CreateEntity(mesh != null ? archetypes.AnimatedWorldObjectArchetype : archetypes.WorldObjectArchetype, "Spell effect", 1);
        entityManager.AddComponent(objectEntity, new SpellEffectTag());

        HasMesh = mesh != null;
        if (mesh != null)
            animation = gameContext.ModelEntities.AddModel(objectEntity, mesh);
        else
        {
            animation = ModelEntitySystem.CreateAnimation(model);
            gameContext.EffectsManager.Attach(objectEntity, animation);
        }
        if (entityManager.HasManagedComponent<M2EffectInstance>(objectEntity))
            effects = entityManager.GetManagedComponent<M2EffectInstance>(objectEntity);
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
            animation.SetNewAnimation = 0; // it may have ended with another one, e.g. with the one of going
            animation.Flags = WDE.MpqReader.DBC.AnimationDataFlags.None;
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
        base.Dispose();
        effects = null;
        animation = null;
    }
}
