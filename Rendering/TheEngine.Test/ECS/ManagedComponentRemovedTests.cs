using System.Collections.Generic;
using NUnit.Framework;
using TheEngine.ECS;
using TheEngine.Managers;

namespace TheEngine.Test.ECS
{
    public class ManagedComponentRemovedTests
    {
        private class Owner : IManagedComponentRemoved
        {
            public readonly List<Entity> Removed = new();
            public void OnRemoved(Entity entity) => Removed.Add(entity);
        }

        private class Other : IManagedComponentData { }

        private IEntityManager entityManager = null!;
        private Archetype archetype = null!;

        [SetUp]
        public void Setup()
        {
            entityManager = new EntityManager(new StatsManager(), null!);
            archetype = entityManager.NewArchetype().WithManagedComponentData<Owner>();
        }

        private (Entity, Owner) Create()
        {
            var entity = entityManager.CreateEntity(archetype);
            return (entity, entityManager.SetManagedComponent(entity, new Owner()));
        }

        [Test]
        public void OnlyTheDestroyedEntityIsTold()
        {
            var (a, ownerA) = Create();
            var (b, ownerB) = Create();
            entityManager.DestroyEntity(a);
            CollectionAssert.AreEqual(new[] { a }, ownerA.Removed);
            Assert.IsEmpty(ownerB.Removed);
            Assert.AreSame(ownerB, entityManager.GetManagedComponent<Owner>(b));
        }

        [Test]
        public void ChildrenAreToldToo()
        {
            var (parent, _) = Create();
            var (child, owner) = Create();
            entityManager.SetParent(child, parent);
            entityManager.DestroyEntity(parent);
            CollectionAssert.AreEqual(new[] { child }, owner.Removed);
        }

        [Test]
        public void ANewComponentDoesNotRemoveTheOthers()
        {
            var (entity, owner) = Create();
            entityManager.AddManagedComponent(entity, new Other());
            Assert.IsEmpty(owner.Removed);
            entityManager.DestroyEntity(entity);
            Assert.AreEqual(1, owner.Removed.Count);
        }

        [Test]
        public void NothingToTellWhenItWasNeverSet()
        {
            Assert.DoesNotThrow(() => entityManager.DestroyEntity(entityManager.CreateEntity(archetype)));
        }
    }
}
