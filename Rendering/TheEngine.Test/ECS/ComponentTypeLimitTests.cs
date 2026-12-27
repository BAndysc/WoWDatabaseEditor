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
        private class Managed<T> : IManagedComponentData where T : unmanaged { }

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

            number = typeof(Zero);
            do
            {
                managed = entityManager.NewArchetype().WithManagedComponentData(typeof(Managed<>).MakeGenericType(number));
                index = managed.ManagedComponents[^1].Index;
                number = typeof(Next<>).MakeGenericType(number);
            } while (index < Archetype.MaxManagedTypes - 1);
            var both = managed.Includes(last);
            entity = entityManager.CreateEntity(both);
            Assert.IsTrue(entityManager.Is(entity, managed));
            Assert.IsTrue(entityManager.Is(entity, last));
            Assert.IsFalse(managed.Contains(last));

            number = typeof(Next<>).MakeGenericType(last.Components[^1].DataType.GetGenericArguments()[0]);
            Assert.Throws<Exception>(() => entityManager.NewArchetype().WithComponentData(typeof(Component<>).MakeGenericType(number)));
        }
    }
}
