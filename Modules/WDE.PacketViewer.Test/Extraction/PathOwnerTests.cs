using System.Numerics;
using NSubstitute;
using NUnit.Framework;
using WDE.Common.Database;
using WDE.PacketViewer.Extraction;
using WDE.PacketViewer.Extraction.Movement;
using WDE.PacketViewer.Mcp.SniffEvents;
using WowPacketParser.Proto;

namespace WDE.PacketViewer.Test.Extraction;

public class PathOwnerTests
{
    private const uint Spawn = 507211;

    [TestCase(Spawn, 0, 90, true)]
    [TestCase(Spawn, 0, 10, false, Description = "it was hardly seen")]
    [TestCase(Spawn, 3, 90, false, Description = "it walks, too")]
    [TestCase(1u, 0, 90, false, Description = "at another spawn")]
    public void AnotherOneStandsAtTheSpawn(uint spawnOfOther, int moves, int seconds, bool isTold)
    {
        const string guid = "standing";
        var sniff = SceneDoubtsTests.NewSniff();
        sniff.Events.Add(new SniffEvent { Type = SniffEventType.InRange, Guid = guid, TimeMs = 0 });
        sniff.Events.Add(new SniffEvent { Type = SniffEventType.OutOfRange, Guid = guid, TimeMs = seconds * 1000 });
        var spawn = Substitute.For<ICreature>();
        spawn.Guid.Returns(spawnOfOther);
        var other = new SniffedObject { Guid = new UniversalGuid(), GuidString = guid, Map = 0, DatabaseCreature = spawn, Moves = moves };
        other.Add(new Sighting(0, new SniffObjectInfo { Guid = guid, Entry = 1, ObjectType = UniversalHighGuid.Creature, FirstPosition = [0, 0, 0] }), new PlayerPhases([]));
        Assert.That(PathOwner.WhoStandsThere([sniff], [other], Spawn, []) != null, Is.EqualTo(isTold));
    }

    [TestCase(3, false)]
    [TestCase(30, true)]
    public void ASpawnFarBesideThePathIsNotSure(float height, bool isTold)
    {
        var path = new PatrolPath { Shape = PatrolShape.Loop, Points = [new TrackPoint(Vector3.Zero), new TrackPoint(new Vector3(50, 0, 0))], Reason = "", Confidence = ExtractionConfidence.High };
        Assert.That(PathOwner.YardsBeside(path, new Vector3(20, 0, height)) != null, Is.EqualTo(isTold));
    }

    [TestCase(2, true)]
    [TestCase(20, false)]
    public void AWayOnAKnownPathIsThatPath(float beside, bool isOn) =>
        Assert.That(PathOwner.IsOn([new Vector3(0, beside, 0), new Vector3(20, beside, 0), new Vector3(45, 0, 0)], [Vector3.Zero, new Vector3(50, 0, 0)]), Is.EqualTo(isOn));
}
