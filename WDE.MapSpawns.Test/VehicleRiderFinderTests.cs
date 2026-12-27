using System.Linq;
using NUnit.Framework;
using WDE.Common.Database;
using WDE.MapSpawns.Models;
using WDE.QueryGenerators.Base;

namespace WDE.MapSpawns.Test;

public class VehicleRiderFinderTests
{
    private static VehicleRiderFinder Create(params VehicleAccessory[] accessories) => new(accessories,
        entry => entry == 99 ? null : new AbstractCreatureTemplate { Entry = entry }, _ => (null, null));

    [Test]
    public void RidersOfTheSpawnGoBeforeThoseOfTheEntry()
    {
        var finder = Create(new(10, false, 0, 1), new(10, false, 1, 2), new(500, true, 0, 3));
        Assert.That(finder.Find(10, 7)!.Select(r => (r.Seat, r.Template.Entry)), Is.EqualTo(new[] { (0, 1u), (1, 2u) }));
        Assert.That(finder.Find(10, 500)!.Select(r => r.Template.Entry), Is.EqualTo(new[] { 3u }));
        // (500 is a guid here, not an entry)
        Assert.That(finder.Find(500, 1), Is.Null);
    }

    [Test]
    public void UnknownRidersAreLeftOut()
    {
        Assert.That(Create(new VehicleAccessory(10, false, 0, 99)).Find(10, 1), Is.Null);
    }

    [Test]
    public void RidersOfRidersEndSomewhere()
    {
        var rider = Create(new(10, false, 0, 11), new(11, false, 2, 10)).Find(10, 1)!.Single();
        Assert.That(rider.Riders!.Single().Seat, Is.EqualTo(2));
        Assert.That(rider.Riders!.Single().Riders!.Single().Riders, Is.Null);
    }
}
