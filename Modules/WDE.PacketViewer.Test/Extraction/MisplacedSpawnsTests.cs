using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using NSubstitute;
using NUnit.Framework;
using WDE.Common.Database;
using WDE.PacketViewer.Extraction;
using WDE.PacketViewer.Mcp.SniffEvents;
using WowPacketParser.Proto;

namespace WDE.PacketViewer.Test.Extraction;

public class MisplacedSpawnsTests
{
    private const uint Entry = 5;

    private static SeenPlace At(float x, int first = 0, int moves = 0)
    {
        var unit = new SniffedObject
        {
            Guid = new UniversalGuid { Entry = Entry }, GuidString = $"{x}/{first}", Map = 0, Moves = moves,
            Sightings = { new Sighting(0, new SniffObjectInfo { FirstPacket = first, LastPacket = first + 10, FirstPosition = [x, 0, 0] }) }
        };
        return new SeenPlace(new Vector3(x, 0, 0), [unit]);
    }

    private static ICreature Spawn(uint guid, float x, MovementType movement = MovementType.Idle)
    {
        var spawn = Substitute.For<ICreature>();
        spawn.Guid.Returns(guid);
        spawn.Entry.Returns(Entry);
        spawn.X.Returns(x);
        spawn.MovementType.Returns(movement);
        return spawn;
    }

    private static (uint Guid, bool IsOnly)? Find(SeenPlace place, ICreature[] spawns, params SeenPlace[] others)
    {
        SeenPlace[] places = [place, .. others];
        var found = new MisplacedSpawns([.. places.SelectMany(p => p.Units)], new Dictionary<uint, IReadOnlyList<ICreature>> { [Entry] = spawns }, places).Find(place);
        return found is { } spawn ? (spawn.Spawn.Guid, spawn.IsOnly) : null;
    }

    [TestCase(10, true)]
    [TestCase(25, true)]
    [TestCase(40, false, Description = "it can be there in another phase")]
    public void TheOnlySpawnIsTheOneWhichWasSeen(float x, bool isFound) => Assert.That(Find(At(0), [Spawn(1, x)]), Is.EqualTo(isFound ? (1u, true) : ((uint, bool)?)null));

    [TestCase(10, true)]
    [TestCase(25, false, Description = "rather another one, which was dead")]
    public void OneOfManyHasToBeCloser(float x, bool isFound) => Assert.That(Find(At(0), [Spawn(1, x), Spawn(2, 500)]), Is.EqualTo(isFound ? (1u, false) : ((uint, bool)?)null));

    /// <summary>(both are there from the packet 0 on, the first one until 10)</summary>
    [TestCase(9, true)]
    [TestCase(10, false, Description = "the packet which takes one away brings the other")]
    public void WhoComesInThePacketInWhichTheOtherLeavesIsNotThereWithIt(int first, bool together)
    {
        var (one, other) = (At(0).Units[0], At(0, first).Units[0]);
        one.First.LastPacket = 10;
        other.First.LastPacket = 30;
        Assert.That(SniffExtractionContext.Overlap(one, other), Is.EqualTo(together));
        Assert.That(SniffExtractionContext.Overlap(other, one), Is.EqualTo(together));
    }

    [Test]
    public void ACorpseIsNotThereAnyMore()
    {
        var (dead, respawned) = (At(0).Units[0], At(0, first: 5).Units[0]);
        Assert.That(SniffExtractionContext.Overlap(dead, respawned), Is.True);
        dead.First.DeathPacket = 4;
        Assert.That(SniffExtractionContext.Overlap(dead, respawned), Is.False);
    }

    [Test]
    public void WhoMovesCanBeAnywhere()
    {
        Assert.That(Find(At(0, moves: 1), [Spawn(1, 10)]), Is.Null);
        Assert.That(Find(At(0), [Spawn(1, 10, MovementType.Random)]), Is.Null);
    }

    [Test]
    public void TheSpawnBelongsToTheClosestPlace()
    {
        Assert.That(Find(At(0), [Spawn(1, 10)], At(12)), Is.Null);
        Assert.That(Find(At(0), [Spawn(1, 10)], At(-12)), Is.EqualTo((1u, false)), "two were there at once: one more spawn is missing");
    }
}
