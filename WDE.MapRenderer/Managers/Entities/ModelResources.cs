using TheEngine.ECS;
using TheEngine.Entities;

namespace WDE.MapRenderer.Managers.Entities;

/// <summary>What an entity with a model has only for itself. It is given back when the entity is destroyed.</summary>
public sealed class ModelResources : IManagedComponentRemoved
{
    private readonly IGameContext gameContext;

    /// <summary>The shared model, to keep its meshes alive.</summary>
    public readonly object Model;

    /// <summary>Copies of the materials of the model: they are shared by everyone with this model, so what is
    /// different for one object (e.g. being half transparent) has to be set on a copy.</summary>
    public readonly List<Material> Materials = new();

    /// <summary>An animation with ranges in the global animation buffers.</summary>
    public readonly M2AnimationComponentData? Animation;

    /// <summary>Not drawn even when the object it is a part of is, e.g. a weapon there is no place for.</summary>
    public bool Hidden;

    public ModelResources(IGameContext gameContext, object model, M2AnimationComponentData? animation)
    {
        this.gameContext = gameContext;
        Model = model;
        Animation = animation;
    }

    public void OnRemoved(Entity entity)
    {
        if (Animation != null)
            gameContext.AnimationSystem.FreeAnimationSlots(Animation);
        foreach (var material in Materials)
            gameContext.Engine.MaterialManager.DisposeMaterial(material);
        Materials.Clear();
    }
}
