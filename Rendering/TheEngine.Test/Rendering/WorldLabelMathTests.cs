using NUnit.Framework;
using TheEngine.Managers;
using TheMaths;

namespace TheEngine.Test.Rendering
{
    public class WorldLabelMathTests
    {
        private const float ViewHeight = 1000;

        // a camera which looks along -z, with a view twice as wide as it is high
        private static readonly Matrix Projection = new()
        {
            M11 = 0.5f, M22 = 1, M33 = -1, M34 = -1, M43 = -0.1f
        };

        private static bool Rect(Vector3 position, Vector2 size, Vector2 pivot, float lift, float minPixels, float maxPixels,
            out Vector2 min, out Vector2 max)
        {
            return WorldLabelMath.TryGetRect(Matrix.Identity, Projection, ViewHeight, position, size, pivot, lift, minPixels, maxPixels, out min, out max);
        }

        [Test]
        public void BehindTheCamera_NoRect()
        {
            Assert.IsFalse(Rect(new Vector3(0, 0, 5), new Vector2(1, 1), new Vector2(0.5f, 1), 0, 0, 0, out _, out _));
        }

        [Test]
        public void PivotIsWhereThePositionIs()
        {
            // in the middle of the view, 10 yards away: one yard is 1 / 20 of the height of the view
            Assert.IsTrue(Rect(new Vector3(0, 0, -10), new Vector2(2, 1), new Vector2(0.5f, 1), 0, 0, 0, out var min, out var max));
            Assert.AreEqual(0.5f, (min.X + max.X) / 2, 1e-5f); // the middle of the text
            Assert.AreEqual(0.5f, max.Y, 1e-5f);                // its bottom
            Assert.AreEqual(0.05f, max.Y - min.Y, 1e-5f);
            Assert.AreEqual(0.05f, max.X - min.X, 1e-5f);       // two yards of a view twice as wide
        }

        [Test]
        public void LiftPutsItHigher()
        {
            Assert.IsTrue(Rect(new Vector3(0, 0, -10), new Vector2(2, 1), new Vector2(0.5f, 1), 1, 0, 0, out var min, out var max));
            Assert.AreEqual(0.45f, max.Y, 1e-5f);
            Assert.AreEqual(0.40f, min.Y, 1e-5f);
        }

        [Test]
        public void FarAway_NotSmallerThanTheLimit()
        {
            // 100 yards away a yard is 5 pixels: with at least 50 pixels for a yard the text is ten times as big
            Assert.IsTrue(Rect(new Vector3(0, 0, -100), new Vector2(2, 1), new Vector2(0.5f, 1), 0, 50, 80, out var min, out var max));
            Assert.AreEqual(50 / ViewHeight, max.Y - min.Y, 1e-5f);
            Assert.AreEqual(0.5f, max.Y, 1e-5f);
        }

        [Test]
        public void Near_NotBiggerThanTheLimit()
        {
            // 2 yards away a yard is 250 pixels
            Assert.IsTrue(Rect(new Vector3(0, 0, -2), new Vector2(2, 1), new Vector2(0.5f, 1), 0, 50, 80, out var min, out var max));
            Assert.AreEqual(80 / ViewHeight, max.Y - min.Y, 1e-5f);
        }
    }
}
