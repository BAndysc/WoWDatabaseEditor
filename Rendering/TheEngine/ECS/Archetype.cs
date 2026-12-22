using System.Collections.Generic;
using System.Text;

namespace TheEngine.ECS
{
    public class Archetype
    {
        private ulong usedComponents;
        private ulong usedManagedComponents;
        private readonly List<IComponentTypeData> components = new();
        public List<IComponentTypeData> Components => components;
        private readonly List<IManagedComponentTypeData> managedComponents = new();
        public List<IManagedComponentTypeData> ManagedComponents => managedComponents;
        private EntityManager entityManager;
        public IEntityManager EntityManager => entityManager;

        /// <summary>One bit per component type: unmanaged ones first, then <see cref="MaxManagedTypes"/> managed ones.</summary>
        public ulong Hash => usedComponents | usedManagedComponents << MaxUnmanagedTypes;

        internal const int MaxUnmanagedTypes = 48;
        internal const int MaxManagedTypes = 64 - MaxUnmanagedTypes;
        
        internal Archetype(EntityManager entityManager)
        {
            this.entityManager = entityManager;
        }
        
        public Archetype WithManagedComponentData<T>() where T : class, IManagedComponentData
        {
            var n = new Archetype(entityManager);
            n.components.AddRange(components);
            n.usedComponents = usedComponents;
            
            n.managedComponents.AddRange(managedComponents);
            var typeData = EntityManager.ManagedTypeData<T>();
            n.managedComponents.Add(typeData);
            n.usedManagedComponents = usedManagedComponents;
            n.usedManagedComponents |= typeData.Hash;

            EntityManager.InstallArchetype(n);
            
            return n;
        }

        public Archetype WithManagedComponentData(Type t)
        {
            var n = new Archetype(entityManager);
            n.components.AddRange(components);
            n.usedComponents = usedComponents;

            n.managedComponents.AddRange(managedComponents);
            var typeData = entityManager.ManagedTypeData(t);
            n.managedComponents.Add(typeData);
            n.usedManagedComponents = usedManagedComponents;
            n.usedManagedComponents |= typeData.Hash;

            EntityManager.InstallArchetype(n);

            return n;
        }

        public Archetype WithComponentData<T>() where T : unmanaged, IComponentData
        {
            return WithComponentData(typeof(T));
        }
        
        internal Archetype WithComponentData(System.Type t)
        {
            var n = new Archetype(entityManager);
            n.managedComponents.AddRange(managedComponents);
            n.usedManagedComponents = usedManagedComponents;

            n.components.AddRange(components);
            // For regular components, create type data with isArray=false explicitly
            var index = entityManager.GetTypeIndex(t);
            var typeData = (IComponentTypeData)Activator.CreateInstance(typeof(ComponentTypeData<>).MakeGenericType(t), index)!;
            entityManager.RegisterTypeData(t, typeData);
            n.components.Add(typeData);
            n.usedComponents = usedComponents;
            n.usedComponents |= typeData.Hash;
            
            EntityManager.InstallArchetype(n);
            
            return n;
        }

        public Archetype Includes(Archetype other)
        {
            var n = new Archetype(entityManager);
            n.managedComponents.AddRange(managedComponents);
            n.usedManagedComponents = usedManagedComponents;
            n.components.AddRange(components);
            n.usedComponents = usedComponents;
            
            foreach (var component in other.Components)
            {
                if ((n.usedComponents & component.Hash) == 0)
                {
                    n.components.Add(component);
                    n.usedComponents |= component.Hash;   
                }
            }
            
            foreach (var component in other.ManagedComponents)
            {
                if ((n.usedManagedComponents & component.Hash) == 0)
                {
                    n.managedComponents.Add(component);
                    n.usedManagedComponents |= component.Hash;   
                }
            }
            
            EntityManager.InstallArchetype(n);
            return n;
        }

        public bool Contains(Archetype other)
        {
            return (usedComponents & other.usedComponents) == other.usedComponents &&
                   (usedManagedComponents & other.usedManagedComponents) == other.usedManagedComponents;
        }

        public override string ToString()
        {
            StringBuilder sb = new();
            foreach (var comp in components)
                sb.Append(comp.DataType.Name + " + ");
            foreach (var comp in managedComponents)
                sb.Append(comp.DataType.Name + " + ");
            return sb.ToString();
        }
    }
}