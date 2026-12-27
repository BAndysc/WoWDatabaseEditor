using Hexa.NET.ImGui;
using TheEngine.Components;
using TheEngine.ECS;
using TheEngine.Entities;
using TheEngine.Interfaces;
using TheEngine.Utils;
using TheMaths;
using WDE.MapRenderer.Managers.Effects;
using WDE.MapRenderer.Managers.Entities;
using WDE.MapRenderer.Managers.Sky;
using WDE.Module.Attributes;
using WDE.MpqReader.DBC;
using WDE.MpqReader.Structures;

namespace WDE.MapRenderer.Managers;

[Flags]
public enum M2Hands
{
    None = 0,
    Right = 1,
    Left = 2
}

public class M2AnimationComponentData : IManagedComponentRemoved
{
    public readonly M2 Model;
    public M2AnimationComponentData? AttachedTo;
    /// <summary>A part of another model which is worn with it (horns, a blindfold): it has the bones of that model
    /// and each of them is where the bone of the same name of that model is.</summary>
    public M2AnimationComponentData? SkinnedBy;
    public int[]? _bonesOfBody; // for each bone the one of the model it is skinned by, -1 = none
    /// <summary>Set by the one who took ranges in the buffers of animations for an entity and has nobody else to
    /// give them back: it is done when the entity is destroyed. (Null: somebody else does it, e.g. ModelResources.)</summary>
    public AnimationSystem? GivesSlotsBackTo;

    public void OnRemoved(Entity entity) => GivesSlotsBackTo?.FreeAnimationSlots(this);

    public AnimationDataFlags Flags = AnimationDataFlags.None;

    public AnimationDataFlags OneShotFlags = AnimationDataFlags.None;
    public int SetNewOneShotAnimation;
    public int SetNewAnimation;
    public M2AttachmentType? AttachmentType;
    public float SpeedModifier = 1;
    /// <summary>When set, how much of the animation has passed (0-1), instead of playing it</summary>
    public float? Progress;
    /// <summary>Of the whole model, on top of what its animation does</summary>
    public float Opacity = 1;
    /// <summary>Animation the upper body loops while the rest plays the other one, -1 = none</summary>
    public int UpperBodyAnimation = -1;
    /// <summary>The one shot animation never takes over the legs</summary>
    public bool OneShotOnUpperBody;
    /// <summary>How far the back and the head are turned to the left on top of the animation, in radians</summary>
    public float SpineTwist, HeadTwist;
    /// <summary>Hands which hold something</summary>
    public M2Hands ClosedHands;
    // don't touch those fields outside of animation system
    public int _currentAnimation;
    public uint _length;
    public int _animInternalIndex;
    public int _repeats; // how many times the sequence still plays before another variation
    public float _time;
    public float _globalTime; // clock of the tracks bound to global sequences, ms
    public AnimationFade _bodyFade;
    public int _currentUpper = -1;
    public int _upperIndex = -1;
    public float _upperTime;
    public uint _upperLength;
    public AnimationFade _upperFade;
    public bool _posed; // the caches hold a pose, not just the defaults
    public int _poseSerial; // goes up with every pose
    public int _poseOfBody = -1; // the pose of the body which a part has the bones of
    public float _sincePose = -1; // ms since the last pose of a model which is far and gets them less often, -1 = it gets them in every frame
    // global buffer offsets (assigned once at entity creation via AnimationSystem.AllocateAnimationSlots)
    public int BoneBase;
    public int ColorBase;
    public int TexTransformBase;
    // per-entity CPU caches (written by Update, uploaded to global buffer by UploadToGpu)
    public Matrix[]? _boneCache;
    public Vector4[]? _colorCache;
    public Matrix[]? _texTransformCache;
    // bit per frame slot of the global buffers which holds the current caches; 0 = the caches changed
    public uint _uploadedSlots;

    public M2AnimationComponentData(M2 model, M2AnimationComponentData? attachedTo = null, M2AttachmentType? attachmentType = null)
    {
        Model = model;
        AttachedTo = attachedTo;
        AttachmentType = attachmentType;
        _currentAnimation = -1;
    }
}

public class Archetypes
{
    private readonly IEntityManager entityManager;
    public Archetype CollisionOnlyArchetype;
    public Archetype RenderEntityArchetype;
    public Archetype TerrainEntityArchetype;
    public Archetype AnimatedEntityArchetype;
    public Archetype StaticM2WorldObjectArchetype;                // <- renderer which is not animated
    public Archetype StaticM2WorldObjectAnimatedArchetype;       // <-- renderer which is animated

    public Archetype CullingArchetype; // objects that are culled by AABB
    public Archetype DynamicObjectArchetype; // object that can move around (DirtyPosition)
    
    public Archetype WorldObjectCollider;

    public Archetype AnimatedWorldObjectArchetype;
    public Archetype WorldObjectArchetype;
    public Archetype CreatureArchetype;
    public Archetype GameObjectArchetype;
    public Archetype AnimatedGameObjectArchetype;
    public Archetype AttachmentArchetype;
    public Archetype WorldObjectMeshRendererArchetype;

    public Archetype PointLightsArchetype;
    public Archetype M2PointLightsArchetype;

    public Archetype LowLevelDetailArchetype;

    public Archetype EffectsArchetype; // models with particles or ribbons
    public Archetype EffectSourceArchetype; // what a model with only particles or ribbons starts as
    public Archetype SkyArchetype;
    public Archetype SkyboxArchetype;
    public Archetype WeatherArchetype;

    public Archetype GroupArchetype; // purely organizational entity used as a hierarchy node (no transform/render data)

    public Archetypes(IEntityManager entityManager)
    {
        this.entityManager = entityManager;
        AnimatedEntityArchetype = entityManager.NewArchetype()
            .WithComponentData<RenderEnabledBit>()
            .WithComponentData<LocalToWorld>()
            .WithManagedComponentData<M2AnimationComponentData>();

        StaticM2WorldObjectArchetype = entityManager.NewArchetype()
            .WithComponentData<RenderEnabledBit>()
            .WithComponentData<LocalToWorld>()
            .WithComponentData<PerformCullingBit>()
            .WithComponentData<WorldMeshBounds>()
            .WithComponentData<MeshBounds>()
            .WithComponentData<MeshRenderer>()
            .WithComponentData<Adt_M2Object>()
            .WithManagedComponentData<MdxRenderer>();

        StaticM2WorldObjectAnimatedArchetype = StaticM2WorldObjectArchetype
            .WithManagedComponentData<M2AnimationComponentData>();

        CollisionOnlyArchetype = entityManager.NewArchetype()
            .WithComponentData<LocalToWorld>()
            .WithComponentData<LegacyCollider>()
            .WithComponentData<WorldMeshBounds>()
            .WithComponentData<MeshRenderer>();
            
        TerrainEntityArchetype = entityManager.NewArchetype()
            .WithComponentData<RenderEnabledBit>()
            .WithComponentData<LocalToWorld>()
            .WithComponentData<PerformCullingBit>()
            .WithComponentData<WorldMeshBounds>()
            .WithComponentData<MeshRenderer>();
        
        RenderEntityArchetype = entityManager.NewArchetype()
            .WithComponentData<RenderEnabledBit>()
            .WithComponentData<LocalToWorld>()
            .WithComponentData<MeshBounds>()
            .WithComponentData<DirtyPosition>()
            .WithComponentData<WorldMeshBounds>()
            .WithComponentData<MeshRenderer>();

        CullingArchetype = entityManager.NewArchetype()
            .WithComponentData<RenderEnabledBit>()
            .WithComponentData<PerformCullingBit>()
            .WithComponentData<WorldMeshBounds>();

        DynamicObjectArchetype = entityManager.NewArchetype()
            .WithComponentData<DirtyPosition>();

        WorldObjectCollider = CollisionOnlyArchetype
            .WithComponentData<MeshBounds>()
            .WithComponentData<DirtyPosition>()
            .WithComponentData<DisabledObjectBit>()
            .WithComponentData<CopyParentTransform>();

        WorldObjectArchetype = entityManager.NewArchetype()
            .WithComponentData<DirtyPosition>()
            .WithComponentData<MeshBounds>()
            .WithComponentData<RenderEnabledBit>()
            .WithComponentData<PerformCullingBit>()
            .WithComponentData<WorldMeshBounds>()
            .WithComponentData<LocalToWorld>()
            .WithComponentData<MeshRenderer>();

        AnimatedWorldObjectArchetype = WorldObjectArchetype
            .WithManagedComponentData<M2AnimationComponentData>()
            .WithManagedComponentData<ModelResources>()
            .WithManagedComponentData<MdxRenderer>();

        CreatureArchetype = AnimatedWorldObjectArchetype
            .WithComponentData<Unit>()
            .WithComponentData<UnitText>()
            .WithComponentData<HeldItems>()
            .WithComponentData<Rider>();

        GameObjectArchetype = WorldObjectArchetype
            .WithManagedComponentData<ModelResources>()
            .WithComponentData<GameObject>();

        AnimatedGameObjectArchetype = AnimatedWorldObjectArchetype
            .WithComponentData<GameObject>();

        AttachmentArchetype = entityManager.NewArchetype()
            .Includes(CullingArchetype)
            .Includes(DynamicObjectArchetype)
            .Includes(RenderEntityArchetype)
            .WithComponentData<LocalToWorld>()
            .WithComponentData<CopyParentTransform>()
            .WithComponentData<MeshBounds>()
            .WithManagedComponentData<ModelResources>()
            .WithManagedComponentData<MdxRenderer>()
            .WithManagedComponentData<M2AnimationComponentData>();

        // Creature/attachment per-renderer child entities no longer use this archetype (renderers are array
        // components on the parent entity now), but ChunkManager still uses it for WMO render entities.
        WorldObjectMeshRendererArchetype = entityManager.NewArchetype()
            .Includes(DynamicObjectArchetype)
            .Includes(CullingArchetype)
            .Includes(RenderEntityArchetype)
            .Includes(StaticM2WorldObjectArchetype)
            .WithComponentData<CopyParentTransform>();

        PointLightsArchetype = entityManager.NewArchetype()
            .WithComponentData<LocalToWorld>()
            .WithComponentData<Light>();

        M2PointLightsArchetype = PointLightsArchetype
            .WithManagedComponentData<AnimatedM2Light>()
            .WithComponentData<CopyParentTransform>()
            .WithComponentData<DirtyPosition>();

        LowLevelDetailArchetype = RenderEntityArchetype
            .WithComponentData<LowDetailData>();

        EffectSourceArchetype = entityManager.NewArchetype()
            .WithComponentData<RenderEnabledBit>()
            .WithComponentData<LocalToWorld>();

        EffectsArchetype = entityManager.NewArchetype()
            .WithComponentData<RenderEnabledBit>()
            .WithComponentData<LocalToWorld>()
            .WithManagedComponentData<M2EffectInstance>();

        SkyArchetype = entityManager.NewArchetype()
            .WithComponentData<RenderEnabledBit>()
            .WithComponentData<Sky.Sky>();

        WeatherArchetype = entityManager.NewArchetype()
            .WithComponentData<Weather.Weather>();

        SkyboxArchetype = AnimatedEntityArchetype
            .WithManagedComponentData<Skybox>();

        GroupArchetype = entityManager.NewArchetype();
    }
}


[AutoRegister]
public class M2AnimationComponentInspector : IInspectorDrawer<M2AnimationComponentData>
{
    private readonly IEntityManager entityManager;

    public M2AnimationComponentInspector(IEntityManager entityManager)
    {
        this.entityManager = entityManager;
    }

    public void Draw(M2AnimationComponentData component)
    {
        ImGui.TextUnformatted("Internal anim index: " + component._animInternalIndex);
        ImGui.TextUnformatted("Current anim: " + component._currentAnimation);
        ImGui.TextUnformatted("Time: " + component._time);
        ImGui.TextUnformatted("Length: " + component._length);
        ImGui.TextUnformatted("Speed modifier: " + component.SpeedModifier);
        ImGui.TextUnformatted("Flags: " + component.Flags);

        var lookup = component.Model.sequenceIdToAnimationLookup;
        List<int> validAnimationIds = new List<int>();
        List<string> validAnimationNames = new List<string>();
        for (int animId = 0; animId < lookup.Length; ++animId)
        {
            if (lookup[animId] != -1)
            {
                validAnimationIds.Add(animId);
                var name = Enum.GetName(typeof(M2AnimationType), animId) ?? $"Anim {animId}";
                validAnimationNames.Add(name);
            }
        }

        int animIndex = 0;
        if (ImGui.Combo("Set Animation", ref animIndex, validAnimationNames.ToArray(), validAnimationNames.Count))
        {
            component.SetNewAnimation = validAnimationIds[animIndex];
        }
    }
}
