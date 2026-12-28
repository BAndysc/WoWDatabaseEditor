using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using WDE.PacketViewer.Extraction.Pools;
using Vector3 = System.Numerics.Vector3;

namespace WDE.PacketViewer.Test.Extraction;

public class SpawnPoolPlanTests
{
    private const int Northrend = 571;
    private static readonly Vector3 New = new(0, 0, 0);

    private static PlacedSpawn Spawn(uint guid, float x) => new(guid, Northrend, new Vector3(x, 0, 0));

    private static SpawnPool Pool(uint id, uint limit, params PlacedSpawn[] spawns) => Fill(new SpawnPool(SpawnPoolKind.Pool, id, limit, "Herbs"), spawns);

    private static SpawnPool Fill(SpawnPool pool, params PlacedSpawn[] spawns)
    {
        foreach (var spawn in spawns)
            pool.Add(spawn);
        return pool;
    }

    private static SpawnPoolPlan? Find(IReadOnlyList<SpawnPool> pools, IEnumerable<PlacedSpawn> siblings, params uint[] there) =>
        SpawnPoolPlan.Find(new SpawnPools(pools), siblings, Northrend, New, there.Contains);

    [Test]
    public void SpawnsOfAZone_TakeTheNewOne()
    {
        PlacedSpawn[] herbs = [Spawn(1, 50), Spawn(2, 90), Spawn(3, 200)];
        var zone = Pool(10, 2, herbs);

        Assert.That(Find([zone], herbs), Is.EqualTo(new SpawnPoolPlan(SpawnPoolStep.Join, zone, 50)));
    }

    [Test]
    public void PoolOfPlaces_GetsAnotherPlace()
    {
        PlacedSpawn[] ores = [Spawn(1, 50), Spawn(2, 90)];
        var zone = Pool(10, 5);
        SpawnPool[] places = [Pool(11, 1, ores[0], Spawn(100, 50)), Pool(12, 1, ores[1])];
        foreach (var place in places)
            zone.Add(place);

        Assert.That(Find([zone, .. places], ores), Is.EqualTo(new SpawnPoolPlan(SpawnPoolStep.JoinWithOwnPlace, zone, 50)));
    }

    [Test]
    public void AnotherOreOnTheSpot_SharesItsPlace()
    {
        var place = Pool(11, 1, Spawn(100, 0.2f));
        Pool(10, 5).Add(place);

        Assert.That(Find([place], []), Is.EqualTo(new SpawnPoolPlan(SpawnPoolStep.Join, place, 0)));
    }

    [Test]
    public void MostNeighboursAreAlwaysThere_SoIsTheNewOne()
    {
        PlacedSpawn[] chests = [Spawn(1, 50), Spawn(2, 90), Spawn(3, 100), Spawn(4, 110)];

        Assert.That(Find([Pool(10, 1, chests[0], chests[1])], chests), Is.Null);
    }

    [Test]
    public void ChoiceOfOnePlace_SaysNothingOfOthers()
    {
        PlacedSpawn[] rares = [Spawn(1, 50)];

        Assert.That(Find([Pool(10, 1, rares[0], Spawn(2, 50))], rares), Is.Null);
    }

    [Test]
    public void AnotherZone_IsNotLookedAt()
    {
        PlacedSpawn[] herbs = [Spawn(1, 5000), Spawn(2, 5100)];

        Assert.That(Find([Pool(10, 1, herbs)], herbs), Is.Null);
    }

    [Test]
    public void AllOfTheLimitWereThere_IsFull()
    {
        PlacedSpawn[] herbs = [Spawn(1, 50), Spawn(2, 90), Spawn(3, 200)];
        var zone = Pool(10, 2, herbs);

        Assert.That(Find([zone], herbs, 1)?.Step, Is.EqualTo(SpawnPoolStep.Join));
        Assert.That(Find([zone], herbs, 1, 3)?.Step, Is.EqualTo(SpawnPoolStep.IsFull));
    }
}
