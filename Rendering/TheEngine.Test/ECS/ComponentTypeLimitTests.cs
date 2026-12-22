using System;
using NUnit.Framework;
using TheEngine.ECS;
using TheEngine.Managers;

namespace TheEngine.Test.ECS
{
    public class ComponentTypeLimitTests
    {
        private struct Zero { }
        private struct Next<T> where T : unmanaged { }
        private struct Component<T> : IComponentData where T : unmanaged { public int Value; }
        private class Managed : IManagedComponentData { }

        [Test]
        public void TypesPast32AreNotMistakenForManagedOnes()
        {
            var entityManager = new EntityManager(new StatsManager(), null!);
            var number = typeof(Zero);
            var last = entityManager.NewArchetype();
            int index;
            do
            {
                last = entityManager.NewArchetype().WithComponentData(typeof(Component<>).MakeGenericType(number));
                index = last.Components[^1].Index;
                number = typeof(Next<>).MakeGenericType(number);
            } while (index < Archetype.MaxUnmanagedTypes - 1);

            var managed = entityManager.NewArchetype().WithManagedComponentData<Managed>();
            Assert.AreNotEqual(last.Hash, managed.Hash);
            Assert.IsFalse(managed.Contains(last));
            Assert.IsFalse(last.Contains(managed));

            var entity = entityManager.CreateEntity(last);
            entityManager.AddManagedComponent(entity, new Managed());
            Assert.IsTrue(entityManager.Is(entity, last));
            Assert.IsTrue(entityManager.Is(entity, managed));

            Assert.Throws<Exception>(() => entityManager.NewArchetype().WithComponentData(typeof(Component<>).MakeGenericType(number)));
        }
    }
}
