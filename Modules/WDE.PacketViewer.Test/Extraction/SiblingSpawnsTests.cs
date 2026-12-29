using System.Linq;
using System.Collections.Generic;
using System.Numerics;
using NSubstitute;
using NUnit.Framework;
using WDE.Common.Database;
using WDE.Common.Utils;
using WDE.PacketViewer.Extraction;
using WDE.PacketViewer.Extraction.Pools;

namespace WDE.PacketViewer.Test.Extraction;

public class SiblingSpawnsTests
{
    private const int Northrend = 571, Dungeon = 600;

    private static ICreature Spawn(int map, RespawnTime respawn, uint? mask, int equipment)
    {
        var spawn = Substitute.For<ICreature>();
        spawn.Map.Returns(map);
        spawn.Respawn.Returns(respawn);
        spawn.SpawnMask.Returns(mask);
        spawn.Difficulties.Returns((string?)null);
        spawn.PhaseMask.Returns((uint?)null);
        spawn.PhaseId.Returns((SmallReadOnlyList<int>?)null);
        spawn.EquipmentId.Returns(equipment);
        return spawn;
    }

    [Test]
    public void MostOfThemDecide()
    {
        ICreature[] spawns =
        [
            Spawn(Northrend, new RespawnTime(300, 400), 1, 1), Spawn(Northrend, new RespawnTime(300, 400), 1, 1),
            Spawn(Dungeon, new RespawnTime(7200), 3, 0)
        ];

        Assert.That(SiblingSpawns.Of(spawns, Dungeon), Is.EqualTo(new SiblingSpawns(new RespawnTime(300, 400), 3, null, 1, null, null, 0)));
        Assert.That(SiblingSpawns.Of(spawns, 0).SpawnMask, Is.Null, "the difficulties of another map say nothing");
    }

    [Test]
    public void ThePhaseIsTheOneOfTheOthersOnTheMap()
    {
        var phased = Spawn(Northrend, default, 1, 0);
        phased.PhaseMask.Returns(4u);
        Assert.That(SiblingSpawns.Of([phased, Spawn(Dungeon, default, 1, 0)], Northrend).PhaseMask, Is.EqualTo(4));

        var withId = Spawn(Northrend, default, 1, 0);
        withId.PhaseId.Returns(new SmallReadOnlyList<int>(180));
        Assert.That(SiblingSpawns.Of([withId], Northrend).PhaseId, Is.EqualTo(180));
    }

    [Test]
    public void ItWandersWhenMostOfThemDo()
    {
        static ICreature Wandering(float distance)
        {
            var spawn = Spawn(Northrend, default, 1, 0);
            spawn.MovementType.Returns(distance > 0 ? MovementType.Random : MovementType.Idle);
            spawn.WanderDistance.Returns(distance);
            return spawn;
        }

        Assert.That(SiblingSpawns.Of([Wandering(5), Wandering(5), Wandering(10), Wandering(0)], Northrend).WanderDistance, Is.EqualTo(5));
        Assert.That(SiblingSpawns.Of([Wandering(5), Wandering(0)], Northrend).WanderDistance, Is.Null);
    }

    [Test]
    public void ASpawnOfAScriptHasNoRespawnTime()
    {
        Assert.That(SiblingSpawns.Of([Spawn(Dungeon, new RespawnTime(-1), 1, 0)], Dungeon).Respawn, Is.Null);
        Assert.That(SiblingSpawns.Of(System.Array.Empty<ICreature>(), Dungeon), Is.EqualTo(default(SiblingSpawns)));
    }

    [TestCase(251, 251, 251, 251u)]
    [TestCase(251, 251, 169, null)]
    [TestCase(251, 251, null, null)]
    public void TheClosestOnesTellThePhase(int first, int second, int? third, uint? phase)
    {
        List<PlacedSpawn> spawns = [At(1, 100, first), At(2, 150, second), At(3, 900, 169), At(4, 1000, 169), At(5, 1100, 169)];
        if (third is { } more)
            spawns.Add(At(6, 200, more));
        Assert.That(SiblingSpawns.PhaseOfNearest(spawns, Northrend, Vector3.Zero), Is.EqualTo(phase));

        static PlacedSpawn At(uint guid, float x, int phase) => new(guid, Northrend, new Vector3(x, 0, 0)) { Phases = new SmallReadOnlyList<int>(phase) };
    }

    [TestCase(0, 300)]
    [TestCase(5000, 30, Description = "in the zone of the many")]
    public void TheRespawnIsTheOneOfThePlace(float x, int seconds)
    {
        var here = Enumerable.Range(0, 10).Select(i => (new RespawnTime(300), new Vector3(i * 50, 0, 0)));
        var far = Enumerable.Range(0, 50).Select(i => (new RespawnTime(30), new Vector3(5000 + i * 50, 0, 0)));
        Assert.That(new SiblingSpawns { Respawn = new RespawnTime(30) }.WithRespawnAround(here.Concat(far), new Vector3(x, 0, 0)).Respawn, Is.EqualTo(new RespawnTime(seconds)));
    }

    [Test]
    public void WithoutSpawnsOnTheMapTheRespawnStays() =>
        Assert.That(new SiblingSpawns { Respawn = new RespawnTime(30) }.WithRespawnAround([], Vector3.Zero).Respawn, Is.EqualTo(new RespawnTime(30)));
}
