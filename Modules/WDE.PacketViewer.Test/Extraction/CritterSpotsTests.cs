using System.Collections.Generic;
using System.Numerics;
using NSubstitute;
using NUnit.Framework;
using WDE.Common.Database;
using WDE.PacketViewer.Extraction;
using WDE.PacketViewer.Mcp.SniffEvents;
using WowPacketParser.Proto;

namespace WDE.PacketViewer.Test.Extraction;

public class CritterSpotsTests
{
    private const uint Leech = 94655, Broodling = 99650, Infernal = 96159, OfSpawn = 7;

    private static SniffedObject Seen(uint entry, int first, ICreature? spawn = null) => new()
    {
        Guid = new UniversalGuid { Entry = entry }, GuidString = $"{entry}/{first}", Map = 0, DatabaseCreature = spawn,
        Sightings = { new Sighting(0, new SniffObjectInfo { FirstPacket = first, LastPacket = first + 10 }) }
    };

    [TestCase(Broodling, 3, 50, true)]
    [TestCase(Broodling, 3, 5, false, Description = "both were there at once")]
    [TestCase(Broodling, 30, 50, false, Description = "it lives elsewhere")]
    [TestCase(Infernal, 3, 50, false, Description = "no critter")]
    public void AnotherCritterCanLiveThere(uint entry, float yards, int otherSeenAt, bool isFound)
    {
        var spawn = Substitute.For<ICreature>();
        spawn.Guid.Returns(OfSpawn);
        spawn.Entry.Returns(entry);
        spawn.X.Returns(yards);
        spawn.MovementType.Returns(MovementType.Random);
        spawn.WanderDistance.Returns(10);
        var leech = Seen(Leech, 0);
        var spots = new CritterSpots([leech, Seen(entry, otherSeenAt, spawn)], new Dictionary<uint, IReadOnlyList<ICreature>> { [entry] = [spawn] }, e => e != Infernal);
        Assert.That(spots.Find(new SeenPlace(Vector3.Zero, [leech]))?.Guid, Is.EqualTo(isFound ? OfSpawn : (uint?)null));
    }
}
