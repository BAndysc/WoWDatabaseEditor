using TheEngine.ECS;
using TheEngine.Entities;
using TheEngine.Interfaces;
using TheEngine.Structures;
using TheMaths;
using WDE.Common.Database;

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
            m2Instance = await gameContext.MdxManager.LoadM2Mesh("world\\arttest\\boxtest\\xyz.m2")!;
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
            gameContext.ModelEntities.AddModel(entity, wmoInstance);

        gameContext.UnitTexts.Attach(entity, gameObjectTemplate?.Name ?? "",
            m2Instance == null ? 1 : UnitTextSystem.GetHeight(m2Instance), new WorldTextStyle { FontSize = 0.22f });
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
