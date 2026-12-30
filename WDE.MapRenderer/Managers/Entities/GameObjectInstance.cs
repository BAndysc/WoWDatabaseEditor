using TheEngine.Components;
using TheEngine.ECS;
using TheEngine.Entities;
using TheEngine.Interfaces;
using TheEngine.Structures;
using TheMaths;
using WDE.Common.Database;
using WDE.Common.Utils;
using WDE.MpqReader.Structures;

namespace WDE.MapRenderer.Managers.Entities;

/// <summary>Gameobject in the world, see <see cref="GameObject"/> for the component of its entity.</summary>
public class GameObjectInstance : WorldObjectInstance
{
    private readonly IGameObjectTemplate? gameObjectTemplate;
    private readonly float? scaleOverride;

    public GameObjectInstance(IGameContext gameContext,
        IGameObjectTemplate gameObjectTemplate,
        uint? gameObjectDisplayId,
        RenderLayer renderLayer) : this(gameContext, gameObjectTemplate, gameObjectDisplayId ?? gameObjectTemplate.DisplayId, null, renderLayer)
    {
    }

    /// <summary>A gameobject known only by its display id (e.g. sniffed, with no template in the database).</summary>
    public GameObjectInstance(IGameContext gameContext,
        IGameObjectTemplate? gameObjectTemplate,
        uint gameObjectDisplayId,
        float? scale,
        RenderLayer renderLayer) : base(gameContext, renderLayer)
    {
        this.gameObjectTemplate = gameObjectTemplate;
        DisplayId = gameObjectDisplayId;
        scaleOverride = scale;
    }

    public uint DisplayId { get; }

    /// <summary>An object which has nothing to draw (a trap, a trigger) gets a marker instead, so that it can be seen and
    /// clicked. Without it only its name is shown.</summary>
    public bool ShowPlaceholder { get; init; } = true;

    public async ValueTask Load()
    {
        var model = await gameContext.MdxManager.LoadGameObjectModel(DisplayId);

        var m2Instance = model?.Item1;
        var wmoInstance = model?.Item2;

        if (ShowPlaceholder && (m2Instance == null || m2Instance.materials.Length <= 0) && (wmoInstance == null || wmoInstance.meshes.Count == 0))
        {
            // lets find some better "placeholder" model
            m2Instance = await gameContext.MdxManager.LoadM2Mesh(gameContext.MdxManager.PlaceholderModel)!;
        }

        if (disposed)
            return; // disposed while the model was loading

        var modelScale = m2Instance?.scale ?? 1;
        var objectScale = scaleOverride ?? (gameObjectTemplate is { Size: > 0 } t ? t.Size : 1);
        var archetypes = gameContext.Archetypes;
        var entity = CreateEntity(m2Instance == null ? archetypes.GameObjectArchetype : archetypes.AnimatedGameObjectArchetype,
            gameObjectTemplate?.Name, modelScale * objectScale);
        gameContext.EntityManager.GetComponent<GameObject>(entity) = new GameObject
        {
            DisplayId = DisplayId, Entry = gameObjectTemplate?.Entry ?? 0, State = 1, ModelScale = modelScale
        };

        if (m2Instance != null)
            gameContext.ModelEntities.AddModel(entity, m2Instance);
        else if (wmoInstance != null)
        {
            gameContext.ModelEntities.AddModel(entity, wmoInstance);
            LoadDoodads(wmoInstance).AsTask().ListenErrors();
        }

        NameEntity = gameContext.UnitTexts.Attach(entity, gameObjectTemplate?.Name ?? "",
            m2Instance == null ? 1 : UnitTextSystem.GetHeight(m2Instance), new WorldTextStyle { FontSize = UnitTextSystem.GameObjectNameSize });
        if (gameObjectTemplate != null)
            gameContext.StatusIconsManager.Register(this, gameObjectTemplate);
    }

    /// <summary>The text over it</summary>
    public Entity NameEntity { get; private set; }

    public override void Dispose()
    {
        if (objectEntity != Entity.Empty)
            gameContext.StatusIconsManager.Unregister(this);
        base.Dispose();
    }

    // a building which is a gameobject is a small one: more than that would be a city
    private const int MaxDoodads = 400;

    /// <summary>The doodads of a building, e.g. the furniture of a house: they go and turn with it.</summary>
    private async ValueTask LoadDoodads(WmoManager.WmoInstance building)
    {
        var doodads = building.wmoData.DoodadsDefinition;
        if (doodads == null || doodads.Length == 0)
            return;
        // the first set: the one which every building of this kind has
        var sets = building.wmoData.DoodadSets;
        uint first = sets is { Length: > 0 } ? sets[0].FirstInstanceIndex : 0;
        uint count = sets is { Length: > 0 } ? sets[0].Count : (uint)doodads.Length;
        uint end = Math.Min(Math.Min(first + count, (uint)doodads.Length), first + MaxDoodads);

        var entityManager = gameContext.EntityManager;
        for (uint i = first; i < end; ++i)
        {
            var doodad = doodads[i];
            var model = await gameContext.MdxManager.LoadM2Mesh(doodad.M2Path);
            if (disposed || objectEntity == Entity.Empty)
                return;
            if (model == null)
                continue;
            var (child, _) = gameContext.ModelEntities.CreateAttached(objectEntity, "Doodad", model, null, null);
            entityManager.GetComponent<CopyParentTransform>(child).Local =
                Matrix.CreateScale(doodad.Scale) * Matrix.CreateFromQuaternion(doodad.Rotation) * Matrix.CreateTranslation(doodad.Position);
        }
    }

    /// <summary>Object scale (the template size unless overridden); the model's own scale is applied on top.</summary>
    public float Scale
    {
        set
        {
            if (objectEntity == Entity.Empty)
                return;
            Transform.Scale = gameContext.EntityManager.GetComponent<GameObject>(objectEntity).ModelScale * value * Vector3.One;
            TransformChanged();
        }
    }

    /// <inheritdoc cref="GameObjectSystem.SetState"/>
    public void SetState(int state, bool playTransition)
    {
        if (objectEntity != Entity.Empty)
            gameContext.GameObjects.SetState(objectEntity, state, playTransition);
    }

    /// <inheritdoc cref="GameObjectSystem.PlayCustomAnimation"/>
    public void PlayCustomAnimation(int index)
    {
        if (objectEntity != Entity.Empty)
            gameContext.GameObjects.PlayCustomAnimation(objectEntity, index);
    }

    /// <inheritdoc cref="GameObjectSystem.PlayAnimation"/>
    public bool PlayAnimation(M2AnimationType animation, bool stay) =>
        objectEntity != Entity.Empty && gameContext.GameObjects.PlayAnimation(objectEntity, animation, stay);

    /// <inheritdoc cref="GameObjectSystem.PlayDespawn"/>
    public bool PlayDespawn() => objectEntity != Entity.Empty && gameContext.GameObjects.PlayDespawn(objectEntity);

    /// <inheritdoc cref="GameObjectSystem.GetDespawnTime"/>
    public uint DespawnTime => objectEntity != Entity.Empty ? gameContext.GameObjects.GetDespawnTime(objectEntity) : 0;

    /// <inheritdoc cref="GameObjectSystem.GetTransitionTime"/>
    public uint GetTransitionTime(int state) => objectEntity != Entity.Empty ? gameContext.GameObjects.GetTransitionTime(objectEntity, state) : 0;

    public Quaternion Rotation
    {
        get => Transform.Rotation;
        set
        {
            Transform.Rotation = value;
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
    }
}
