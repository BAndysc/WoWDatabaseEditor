using System.Collections.Generic;
using System.Numerics;
using NSubstitute;
using NUnit.Framework;
using WDE.Common.Database;
using WDE.PacketViewer.Extraction;
using WDE.PacketViewer.Extraction.Extractors;
using WDE.PacketViewer.Mcp.SniffEvents;

namespace WDE.PacketViewer.Test.Extraction;

public class RespawnedSpawnsTests
{
    private const uint SpawnGuid = 7;

    private readonly ICreature spawn = Spawn();

    private static ICreature Spawn()
    {
        var creature = Substitute.For<ICreature>();
        creature.Guid.Returns(SpawnGuid);
        return creature;
    }

    private static SniffedObject Unit(int sniff, int first, int last, ICreature? spawn = null) => new()
    {
        Guid = default, GuidString = $"{sniff}:{first}", Map = 0, DatabaseCreature = spawn,
        Sightings = { new Sighting(sniff, new SniffObjectInfo { FirstPacket = first, LastPacket = last }) }
    };

    private RespawnedSpawns Spawns(params SniffedObject[] seen) =>
        new(seen, new Dictionary<uint, IReadOnlyList<ICreature>> { [0] = [spawn] });

    private static SeenPlace Place(float x, SniffedObject unit) => new(new Vector3(x, 0, 0), [unit]);

    [Test]
    public void TheNextOneNearTheSpawnIsItsRespawn() =>
        Assert.That(Spawns(Unit(0, 10, 50, spawn)).Find(Place(12, Unit(0, 60, 90))), Is.EqualTo(new RespawnedSpawn(SpawnGuid, 12)));

    [TestCase(12, 0, 40, Description = "both were there")]
    [TestCase(80, 0, 60, Description = "far away")]
    [TestCase(12, 1, 60, Description = "another sniff tells nothing about both")]
    public void OthersAreNot(float x, int sniff, int first) =>
        Assert.That(Spawns(Unit(0, 10, 50, spawn)).Find(Place(x, Unit(sniff, first, 90))), Is.Null);

    [Test]
    public void ASpawnHasOneCreatureAtATime()
    {
        var spawns = Spawns(Unit(0, 10, 50, spawn));
        Assert.That(spawns.Find(Place(12, Unit(0, 60, 90))), Is.Not.Null);
        Assert.That(spawns.Find(Place(-8, Unit(0, 70, 95))), Is.Null, "seen together with the respawn");
        Assert.That(spawns.Find(Place(6, Unit(0, 120, 130))), Is.Not.Null, "the respawn after that");
    }
}
