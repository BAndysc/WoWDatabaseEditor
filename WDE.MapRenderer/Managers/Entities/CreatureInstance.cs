using TheEngine.ECS;
using TheEngine.Entities;
using TheEngine.Structures;
using TheMaths;
using WDE.Common.Database;
using WDE.MapRenderer.Utils;
using WDE.MpqReader.Structures;

namespace WDE.MapRenderer.Managers.Entities;

/// <summary>Creature or player in the world, see <see cref="Unit"/>, <see cref="HeldItems"/>, <see cref="Rider"/> and
/// <see cref="UnitText"/> for the components of its entity.</summary>
public class CreatureInstance : WorldObjectInstance
{
    private readonly ICreatureTemplate? creatureTemplate;
    private readonly string unitName;
    // set = a character model dressed this way instead of the model of the display id
    private readonly CharacterAppearance? characterAppearance;
    public readonly uint CreatureDisplayId;

    public M2AnimationComponentData masterAnimation = null!;

    /// <summary>A creature whose model has nothing to draw (a trigger) gets a marker instead, so that it can be seen and
    /// clicked. Without it only its particles and name are shown, like in the game.</summary>
    public bool ShowPlaceholder { get; init; } = true;

    /// <summary>Only what it wears and holds is drawn, not itself (the flag of the unit, at first the one of the
    /// template). Those are mostly triggers: with <see cref="ShowPlaceholder"/> they have the same marker.</summary>
    public bool HidesBody { get; init; }

    /// <summary>Its files are read ahead of the ones of everything else which loads: for the one unit which the user
    /// looks at.</summary>
    public bool LoadsFirst { get; init; }

    public CreatureInstance(IGameContext gameContext,
        ICreatureTemplate creatureTemplate,
        uint? creatureDisplayId,
        RenderLayer renderLayer) : base(gameContext, renderLayer)
    {
        this.creatureTemplate = creatureTemplate;
        unitName = creatureTemplate.Name;
        HidesBody = (creatureTemplate.UnitFlags2 & GameDefines.UnitFlags2.HideBody) != 0;
        CreatureDisplayId = creatureDisplayId ?? creatureTemplate.GetRandomModel();
    }

    public CreatureInstance(IGameContext gameContext,
        string playerName,
        uint displayId,
        RenderLayer renderLayer,
        CharacterAppearance? characterAppearance = null) : base(gameContext, renderLayer)
    {
        unitName = playerName;
        CreatureDisplayId = displayId;
        this.characterAppearance = characterAppearance;
    }

    public async ValueTask Load()
    {
        if (LoadsFirst)
            gameContext.MdxManager.ReadAheadOfOthers();
        var mdxManager = gameContext.MdxManager;
        MdxManager.MdxInstance? instance = null;
        if (characterAppearance.HasValue)
            instance = await mdxManager.LoadCharacterModel(characterAppearance.Value);
        instance ??= await mdxManager.LoadCreatureModel(CreatureDisplayId);

        if (instance == null || instance.materials.Length <= 0 && ShowPlaceholder)
        {
            // lets find some better "placeholder" model
            instance = await mdxManager.LoadM2Mesh(mdxManager.PlaceholderModel);
        }

        var marker = HidesBody && ShowPlaceholder ? await mdxManager.LoadM2Mesh(mdxManager.PlaceholderModel) : null;

        if (disposed)
            return; // we are disposed, so we don't need to load anything

        Mdx = instance!;
        BaseScale = Mdx.scale * (creatureTemplate?.GetScale(CreatureDisplayId) ?? 1);

        var entityManager = gameContext.EntityManager;
        var models = gameContext.ModelEntities;
        var entity = CreateEntity(gameContext.Archetypes.CreatureArchetype, unitName, BaseScale);
        entityManager.GetComponent<Unit>(entity) = new Unit
        {
            DisplayId = CreatureDisplayId, Entry = creatureTemplate?.Entry ?? 0, BaseScale = BaseScale
        };
        entityManager.GetComponent<HeldItems>(entity) = new HeldItems { Sheath = SheathState.Melee };
        entityManager.GetComponent<Rider>(entity) = default;
        masterAnimation = models.AddModel(entity, Mdx, hideInactiveParts: true, withoutMesh: HidesBody);
        if (marker != null)
            models.CreateAttached(entity, "Marker", marker, null, null);

        // helm and shoulders
        if (Mdx.attachments != null)
        {
            foreach (var (attachmentType, itemModel) in Mdx.attachments)
            {
                if (itemModel.skinnedByOwner && HidesBody)
                    continue;
                if (itemModel.skinnedByOwner)
                    models.CreateAttached(entity, "Part of the body", itemModel, masterAnimation, null).Animation.SkinnedBy = masterAnimation;
                else
                    models.CreateAttached(entity, "Worn item", itemModel, masterAnimation, attachmentType);
            }
        }

        var texts = gameContext.UnitTexts;
        texts.SetName(entity, unitName, creatureTemplate?.SubName,
            creatureTemplate == null ? UnitTextSystem.PlayerColor : texts.GetNameColor(creatureTemplate.FactionTemplate), Mdx);

        if (creatureTemplate != null)
            gameContext.StatusIconsManager.Register(this, creatureTemplate);
    }

    public override void Dispose()
    {
        if (objectEntity != Entity.Empty)
            gameContext.StatusIconsManager.Unregister(this);
        base.Dispose();
        Mdx = null;
    }

    public MdxManager.MdxInstance? Mdx { get; private set; }
    public M2? Model => Mdx?.model;

    /// <summary>Size of the instance when it stands on its own (known once loaded)</summary>
    public float BaseScale { get; private set; } = 1;

    /// <summary>The size of the unit itself, e.g. as the server sent it. The model has a size of its own on top of it.</summary>
    public float ObjectScale
    {
        set
        {
            if (objectEntity == Entity.Empty || Mdx == null)
                return;
            BaseScale = Mdx.scale * value;
            gameContext.EntityManager.GetComponent<Unit>(objectEntity).BaseScale = BaseScale;
            Transform.Scale = BaseScale * Vector3.One;
            TransformChanged();
        }
    }

    public float Orientation
    {
        get
        {
            var rot = Transform.Rotation;
            return rot.Angle() * rot.Axis().Z;
        }
        set
        {
            Transform.Rotation = Utilities.FromEuler(0, MathUtil.RadiansToDegrees(value), 0);
            TransformChanged();
        }
    }

    public M2AnimationType Animation
    {
        set => gameContext.AnimationSystem.Play(masterAnimation, value);
    }

    /// <summary>What the arms do while the legs go on with <see cref="Animation"/>, null = the same.</summary>
    public M2AnimationType? UpperBodyAnimation
    {
        set => gameContext.AnimationSystem.PlayOnUpperBody(masterAnimation, value);
    }

    public M2AnimationType OneShotAnimation
    {
        set => gameContext.AnimationSystem.PlayOnce(masterAnimation, value);
    }

    /// <summary>How long the animation takes, in milliseconds, 0 = the model has none.</summary>
    public float GetDuration(M2AnimationType type) => Model is { } model ? gameContext.AnimationSystem.GetDuration(model, type) : 0;

    /// <summary>Has it a back or a head which can look aside from where the legs go?</summary>
    public bool CanTwist => Model is { } model && (model.SpineBone >= 0 || model.HeadBone >= 0);

    /// <summary>Looks aside from where the body is turned, by an angle to the left.</summary>
    public void LookAside(float angle)
    {
        if (Model is { } model)
            (masterAnimation.SpineTwist, masterAnimation.HeadTwist) =
                angle == 0 ? default : BodyTwist.Split(angle, model.SpineBone >= 0 && Mount == null, model.HeadBone >= 0);
    }

    public float AnimationSpeed
    {
        set => masterAnimation.SpeedModifier = value;
    }

    /// <inheritdoc cref="AnimationSystem.GetMoveSpeed"/>
    public float GetAnimationMoveSpeed(M2AnimationType type)
    {
        return Mdx == null ? 0 : gameContext.AnimationSystem.GetMoveSpeed(Mdx.model, type) * BaseScale;
    }

    public MdxManager.MdxInstance? Mount
    {
        get => gameContext.Mounts.GetMount(objectEntity);
        set => gameContext.Mounts.SetMount(objectEntity, value);
    }

    /// <summary>What the mount does under its rider (who sits whatever it does), and how fast. Nothing without a mount.</summary>
    public void SetMountAnimation(M2AnimationType type, float speed)
    {
        if (Mount == null || masterAnimation.AttachedTo is not { } mount)
            return;
        gameContext.AnimationSystem.Play(mount, type);
        mount.SpeedModifier = speed;
    }

    /// <summary>Whether the model has this very animation (not one in place of it).</summary>
    public bool HasAnimation(M2AnimationType type) => Model?.GetAnimationIndexByAnimationId((int)type) != null;

    /// <summary>Whether the model of the mount has this very animation (not one in place of it); false without a mount.</summary>
    public bool MountHasAnimation(M2AnimationType type) =>
        Mount is { } mount && mount.model.GetAnimationIndexByAnimationId((int)type) != null;

    /// <summary>As <see cref="GetAnimationMoveSpeed"/>, of the mount; 0 without one.</summary>
    public float GetMountMoveSpeed(M2AnimationType type) =>
        Mount is { } mount ? gameContext.AnimationSystem.GetMoveSpeed(mount.model, type) : 0;

    public ValueTask LoadMount(uint mountDisplayId) => gameContext.Mounts.SetMount(objectEntity, mountDisplayId);

    /// <summary>Its model has nothing which is drawn, the way of triggers and other helpers of scripts</summary>
    public bool DrawsNothing => HidesBody || Mdx is { materials.Length: 0 };

    /// <summary>Hides the name and the title above the unit, or shows them again.</summary>
    public void SetNameHidden(bool hidden)
    {
        if (objectEntity != Entity.Empty)
            gameContext.UnitTexts.SetNameHidden(objectEntity, hidden);
    }

    public void Say(CreatureTextType textType, string text) => gameContext.UnitTexts.Say(objectEntity, textType, text);

    public void StopSaying() => gameContext.UnitTexts.StopSaying(objectEntity);

    /// <inheritdoc cref="HeldItems.ReadyAnimation"/>
    public M2AnimationType ReadyAnimation => gameContext.EntityManager.GetComponent<HeldItems>(objectEntity).ReadyAnimation;

    /// <summary>Swings the weapon once.</summary>
    public void Attack(bool offHand) => OneShotAnimation = gameContext.EntityManager.GetComponent<HeldItems>(objectEntity).GetAttackAnimation(offHand);

    /// <summary>What the unit does about a blow, unless it is busy with its own.</summary>
    public void Defend(MeleeDefense defense)
    {
        if (masterAnimation.SetNewOneShotAnimation > 0)
            return;
        ref readonly var items = ref gameContext.EntityManager.GetComponent<HeldItems>(objectEntity);
        OneShotAnimation = defense switch
        {
            MeleeDefense.Dodge => M2AnimationType.Dodge,
            MeleeDefense.Parry => items.ParryAnimation,
            MeleeDefense.Block => items.HasShield ? M2AnimationType.ShieldBlock : items.ParryAnimation,
            MeleeDefense.CriticallyWounded => M2AnimationType.CombatCritical,
            _ => M2AnimationType.CombatWound
        };
    }

    /// <inheritdoc cref="HeldItemSystem.SetSheathState"/>
    public void SetSheathState(SheathState state, bool animate) => gameContext.HeldItems.SetSheathState(objectEntity, state, animate);

    /// <inheritdoc cref="HeldItemSystem.SetItem(Entity, int, uint, CancellationToken)"/>
    public ValueTask SetVirtualItem(int slot, uint itemId, CancellationToken cancellationToken)
        => gameContext.HeldItems.SetItem(objectEntity, slot, itemId, cancellationToken);
}
