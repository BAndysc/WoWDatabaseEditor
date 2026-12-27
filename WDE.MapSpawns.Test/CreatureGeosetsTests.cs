using NUnit.Framework;
using WDE.MpqReader.DBC;

namespace WDE.MapSpawns.Test;

public class CreatureGeosetsTests
{
    [Test]
    public void ArmorIsHiddenUnlessTheDisplayAsksForIt()
    {
        var geosets = new CreatureGeosets();
        geosets.Add(2, 0, 1);

        Assert.IsTrue(CreatureGeosets.IsShown(geosets.Get(1, 0), 0));
        Assert.IsFalse(CreatureGeosets.IsShown(geosets.Get(1, 0), 101));
        Assert.IsTrue(CreatureGeosets.IsShown(geosets.Get(2, 0), 101));
        Assert.IsFalse(CreatureGeosets.IsShown(geosets.Get(2, 0), 102));
        Assert.IsFalse(CreatureGeosets.IsShown(geosets.Get(2, 0), 201));
    }

    [Test]
    public void EveryGroupHasItsOwnPart()
    {
        var geosets = new CreatureGeosets();
        geosets.Add(1, 0, 3);
        geosets.Add(1, 15, 15);

        var parts = geosets.Get(1, 0);
        Assert.IsTrue(CreatureGeosets.IsShown(parts, 103));
        Assert.IsTrue(CreatureGeosets.IsShown(parts, 1615));
        Assert.IsFalse(CreatureGeosets.IsShown(parts, 1701));
    }

    [Test]
    public void OlderClientsHaveItInTheRowOfTheDisplay()
    {
        Assert.IsTrue(CreatureGeosets.IsShown(new CreatureGeosets().Get(1, 0x21), 202));
    }
}
