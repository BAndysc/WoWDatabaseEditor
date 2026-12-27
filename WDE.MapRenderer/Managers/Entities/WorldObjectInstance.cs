using TheEngine.Components;
using TheEngine.ECS;
using TheEngine.Entities;
using TheEngine.Structures;
using TheMaths;

namespace WDE.MapRenderer.Managers.Entities;

/// <summary>Handle to the entity of a world object: loads and destroys it. The state is in the components of the
/// entity, what is done with it in the systems (see <see cref="ModelEntitySystem"/>).</summary>
public abstract class WorldObjectInstance : System.IDisposable
{
    protected readonly IGameContext gameContext;
    protected readonly RenderLayer renderLayer;
    protected Entity objectEntity;
    protected bool disposed;

    protected WorldObjectInstance(IGameContext gameContext, RenderLayer renderLayer)
    {
        this.gameContext = gameContext;
        this.renderLayer = renderLayer;
    }

    /// <summary>Empty until the model is loaded</summary>
    public Entity WorldObjectEntity => objectEntity;

    protected Entity CreateEntity(Archetype archetype, string? name, float scale)
    {
        var entityManager = gameContext.EntityManager;
        objectEntity = entityManager.CreateEntity(archetype, name!);
        objectEntity.SetTRS(entityManager, Vector3.Zero, Quaternion.Identity, scale * Vector3.One);
        objectEntity.SetDirtyPosition(entityManager);
        objectEntity.SetRenderLayer(entityManager, renderLayer);
        return objectEntity;
    }

    protected ref LocalToWorld Transform => ref gameContext.EntityManager.GetComponent<LocalToWorld>(objectEntity);

    protected void TransformChanged() => objectEntity.SetDirtyPosition(gameContext.EntityManager);

    public Matrix LocalToWorld
    {
        get => Transform;
        set
        {
            Transform.Matrix = value;
            TransformChanged();
        }
    }

    public Vector3 Position
    {
        get => Transform.Position;
        set
        {
            Transform.Position = value;
            TransformChanged();
        }
    }

    public bool EnableRendering
    {
        set => gameContext.ModelEntities.SetVisible(objectEntity, value);
    }

    /// <summary>Drops live particles and trails of this object (it jumped to another place or time).</summary>
    public void ClearEffects()
    {
        if (objectEntity != Entity.Empty)
            gameContext.ModelEntities.ClearEffects(objectEntity);
    }

    /// <summary>The dithered "half transparent" look (pending-delete spawns, placement phantoms).</summary>
    public void SetTranslucent(bool translucent)
    {
        if (objectEntity != Entity.Empty)
            gameContext.ModelEntities.SetTranslucent(objectEntity, translucent);
    }

    /// <inheritdoc cref="ModelEntitySystem.SetOpacity"/>
    public void SetOpacity(float opacity)
    {
        if (objectEntity != Entity.Empty)
            gameContext.ModelEntities.SetOpacity(objectEntity, opacity);
    }

    // Entities of others which are kept below this one in the tree of the scene (an effect on a unit). They are
    // not its own: they are let go before it is destroyed, or they would be destroyed with it under the hands of
    // who owns them.
    private List<Entity>? guests;

    /// <summary>Puts an entity of somebody else below this one in the tree of the scene; nothing when this one is
    /// not loaded yet.</summary>
    public bool TakeIn(Entity guest)
    {
        if (objectEntity == Entity.Empty || disposed)
            return false;
        (guests ??= new()).Add(guest);
        gameContext.EntityManager.SetParent(guest, objectEntity);
        return true;
    }

    /// <summary>The entity which was taken in goes below another one (or to the top of the tree)</summary>
    public void LetGo(Entity guest, Entity newParent)
    {
        guests?.Remove(guest);
        if (gameContext.EntityManager.Exist(guest))
            gameContext.EntityManager.SetParent(guest, newParent);
    }

    public virtual void Dispose()
    {
        if (disposed)
            throw new Exception("Double dispose!");
        disposed = true;
        if (objectEntity == Entity.Empty)
            return; // not yet loaded: Load() bails out when it resumes
        if (guests != null)
        {
            foreach (var guest in guests)
            {
                if (gameContext.EntityManager.Exist(guest))
                    gameContext.EntityManager.SetParent(guest, Entity.Empty);
            }
            guests.Clear();
        }
        // everything attached goes with it, and the components give back what they own
        gameContext.EntityManager.DestroyEntity(objectEntity);
        objectEntity = Entity.Empty;
    }
}
