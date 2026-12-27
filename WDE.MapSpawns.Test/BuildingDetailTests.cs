using System.Numerics;
using NUnit.Framework;
using TheMaths;
using WDE.MapRenderer.Managers.Entities;

namespace WDE.MapSpawns.Test;

public class BuildingDetailTests
{
    [TestCase(10f, 1)]
    [TestCase(10f, 3)]
    [TestCase(100f, 2)]
    [TestCase(1500f, 3)]
    public void ExactlyOneLookIsSeenFromAnywhere(float size, int simplerLooks)
    {
        var building = new BoundingBox(new Vector3(-size / 2), new Vector3(size / 2));
        int last = 0;
        for (float x = 0; x < 5000; x += 7)
        {
            int seen = -1;
            for (int look = 0; look <= simplerLooks; ++look)
            {
                if (!BuildingDetail.Of(in building, look, simplerLooks).IsSeenFrom(new Vector3(x, 0, 0), 1))
                    continue;
                Assert.AreEqual(-1, seen);
                seen = look;
            }
            Assert.GreaterOrEqual(seen, last); // simpler and simpler
            last = seen;
        }
        Assert.AreEqual(simplerLooks, last);
    }

    [Test]
    public void TheBuildingItselfIsSeenFromInsideAndNear()
    {
        var building = new BoundingBox(new Vector3(-500), new Vector3(500));
        var detail = BuildingDetail.Of(in building, 0, 2);
        Assert.IsTrue(detail.IsSeenFrom(new Vector3(499, 0, 0), 1));
        Assert.IsTrue(detail.IsSeenFrom(new Vector3(790, 0, 0), 1));
        Assert.IsFalse(detail.IsSeenFrom(new Vector3(810, 0, 0), 1));
        Assert.IsTrue(detail.IsSeenFrom(new Vector3(810, 0, 0), 2)); // the view distance chosen by the user
    }
}

public class ModelDetailTests
{
    [Test]
    public void SomethingSmallIsSimplerSoonerThanSomethingBig()
    {
        Assert.AreEqual(0, ModelDetail.LookFrom(-3, 20, 3, 1)); // inside of it
        Assert.AreEqual(0, ModelDetail.LookFrom(39, 1, 3, 1));
        Assert.AreEqual(1, ModelDetail.LookFrom(41, 1, 3, 1));
        Assert.AreEqual(2, ModelDetail.LookFrom(81, 1, 3, 1));
        Assert.AreEqual(3, ModelDetail.LookFrom(161, 1, 3, 1));
        Assert.AreEqual(3, ModelDetail.LookFrom(9999, 1, 3, 1));
        Assert.AreEqual(1, ModelDetail.LookFrom(9999, 1, 1, 1));
        Assert.AreEqual(0, ModelDetail.LookFrom(159, 20, 3, 1));
        Assert.AreEqual(0, ModelDetail.LookFrom(299, 100, 3, 1));
        Assert.AreEqual(1, ModelDetail.LookFrom(301, 100, 3, 1));
        Assert.AreEqual(0, ModelDetail.LookFrom(301, 100, 3, 2)); // the view distance chosen by the user
    }
}
