using NUnit.Framework;
using TheEngine.Components;
using TheEngine.ECS;
using TheEngine.Managers;

namespace TheEngine.Test.ECS
{
    public class Utf8StringArenaTests
    {
        private static Utf8StringArena arena = null!;

        private struct Label : IComponentData
        {
            public Utf8String Text;
            public static void OnRemoved(Engine engine, Entity entity, ref Label label) => arena.Free(ref label.Text);
        }

        [SetUp]
        public void Setup() => arena = new Utf8StringArena();

        [TearDown]
        public void TearDown() => arena.Dispose();

        [TestCase("")]
        [TestCase("a")]
        [TestCase("exactly15 bytes")]
        [TestCase("exactly 16 bytes")]
        [TestCase("zażółć gęślą jaźń\nПривет 你好 🐉")]
        public void KeepsText(string text)
        {
            var s = arena.Allocate(text);
            Assert.AreEqual(text, s.ToString());
            arena.Free(ref s);
            Assert.AreEqual(0, s.Length);
            Assert.AreEqual(0, arena.Count);
        }

        [Test]
        public void TextsOfAllLengthsDontOverlap()
        {
            var texts = new Utf8String[5000];
            for (int i = 0; i < texts.Length; ++i)
                texts[i] = arena.Allocate(new string((char)('a' + i % 26), i));
            for (int i = 0; i < texts.Length; i += 2)
                arena.Set(ref texts[i], new string('#', texts.Length - i));
            for (int i = 0; i < texts.Length; ++i)
                Assert.AreEqual(i % 2 == 0 ? new string('#', texts.Length - i) : new string((char)('a' + i % 26), i), texts[i].ToString());
            for (int i = 0; i < texts.Length; ++i)
                arena.Free(ref texts[i]);
            Assert.AreEqual(0, arena.Count);
        }

        [Test]
        public void MemoryIsReused()
        {
            for (int i = 0; i < 100_000; ++i)
            {
                var s = arena.Allocate("Some creature");
                arena.Free(ref s);
            }
            Assert.AreEqual(1, arena.BlockCount);
        }

        [Test]
        public void TextLivesAsLongAsTheEntity()
        {
            var entityManager = new EntityManager(new StatsManager(), null!);
            var archetype = entityManager.NewArchetype().WithComponentData<Label>();
            var a = entityManager.CreateEntity(archetype);
            var b = entityManager.CreateEntity(archetype);
            entityManager.GetComponent<Label>(a).Text = arena.Allocate("first");
            entityManager.GetComponent<Label>(b).Text = arena.Allocate("second");

            entityManager.AddComponent(a, new DisabledObjectBit()); // moves it to another archetype
            Assert.AreEqual(2, arena.Count);
            Assert.AreEqual("first", entityManager.GetComponent<Label>(a).Text.ToString());
            Assert.AreEqual("second", entityManager.GetComponent<Label>(b).Text.ToString());

            entityManager.DestroyEntity(b);
            Assert.AreEqual(1, arena.Count);
            var c = entityManager.CreateEntity(archetype); // in the place of b, without its text
            entityManager.DestroyEntity(c);
            Assert.AreEqual(1, arena.Count);

            entityManager.Dispose();
            Assert.AreEqual(0, arena.Count);
        }
    }
}
