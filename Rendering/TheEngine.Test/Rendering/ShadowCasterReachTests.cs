using NUnit.Framework;
using TheEngine.Rendering;

namespace TheEngine.Test.Rendering
{
    public class ShadowCasterReachTests
    {
        private const float ShadowDistance = 300;

        [Test]
        public void CasterNearbyIsCoveredWhole()
        {
            Assert.AreEqual(450, ObjectDrawRenderStage.LimitCasterReach(450, ShadowDistance));
        }

        [Test]
        public void BrokenBoundsDontStretchTheShadowCamera()
        {
            float limit = ObjectDrawRenderStage.LimitCasterReach(1e9f, ShadowDistance);
            Assert.Less(limit, 1e5f);
            Assert.AreEqual(limit, ObjectDrawRenderStage.LimitCasterReach(float.PositiveInfinity, ShadowDistance));
            Assert.AreEqual(limit, ObjectDrawRenderStage.LimitCasterReach(float.NaN, ShadowDistance));
        }
    }
}
