using System.Collections.Generic;
using System.Numerics;
using NUnit.Framework;
using WDE.Common.DBC;
using WDE.MpqReader.DBC;

namespace WDE.MapSpawns.Test;

/// <summary>The outlines on a map which have a light of their own.</summary>
public class ZoneLightTests
{
    // a square of 400 yards, in the order of the numbers of its corners and not of the rows
    private static ZoneLight Square(float minZ = -64000, float maxZ = 64000)
    {
        var store = new ZoneLightStore(
            new LegionCharacterTablesTests.Table(new LegionCharacterTablesTests.Row(7, ("MapID", 1), ("LightID", 30), ("Zmin", minZ), ("Zmax", maxZ))),
            new LegionCharacterTablesTests.Table(
                Corner(1, 2, 400, 400), Corner(2, 0, 0, 0), Corner(3, 3, 0, 400), Corner(4, 1, 400, 0)));
        return store.GetZones(1)[0];
    }

    private static LegionCharacterTablesTests.Row Corner(int id, int order, float x, float y) =>
        new(id, ("ZoneLightID", 7), ("PointOrder", order), ("Pos", new[] { x, y }));

    [TestCase(200, 200, 1f)]
    [TestCase(25, 200, 0.75f)]
    [TestCase(0, 200, 0.5f)]
    [TestCase(-25, 200, 0.25f)]
    [TestCase(-50, 200, 0f)]
    [TestCase(-1000, 200, 0f)]
    [TestCase(500, 500, 0f)]
    public void TheLightComesInOnBothSidesOfTheBorder(float x, float y, float expected)
    {
        Assert.AreEqual(expected, Square().GetWeight(new Vector3(x, y, 50)), 0.001f);
    }

    [TestCase(-1300, 1f)]
    [TestCase(-1400, 0.5f)]
    [TestCase(-1500, 0f)]
    public void AboveAnotherZoneItHasABottom(float z, float expected)
    {
        Assert.AreEqual(expected, Square(minZ: -1400).GetWeight(new Vector3(200, 200, z)), 0.001f);
    }

    [Test]
    public void OnesWhichOnlySomePlayersSeeAreLeftOut()
    {
        var store = new ZoneLightStore(
            new LegionCharacterTablesTests.Table(new LegionCharacterTablesTests.Row(7, ("MapID", 1), ("LightID", 30), ("PlayerConditionID", 5))),
            new LegionCharacterTablesTests.Table());
        Assert.IsEmpty(store.GetZones(1));
        Assert.IsEmpty(store.GetZones(2));
    }
}
