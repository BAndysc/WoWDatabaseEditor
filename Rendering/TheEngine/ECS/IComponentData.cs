namespace TheEngine.ECS
{
    public interface IComponentData
    {
        
    }
    
    public interface IManagedComponentData
    {
        
    }

    /// <summary>A managed component which owns something: it is told when its entity is destroyed (not when the
    /// engine shuts down). It must not create or destroy entities then.</summary>
    public interface IManagedComponentRemoved : IManagedComponentData
    {
        void OnRemoved(Entity entity);
    }
}