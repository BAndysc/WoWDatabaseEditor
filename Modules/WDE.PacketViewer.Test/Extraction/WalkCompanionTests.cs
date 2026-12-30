using NSubstitute;
using NUnit.Framework;
using WDE.Common.Database;
using WDE.PacketViewer.Extraction;
using WDE.PacketViewer.Extraction.Extractors;
using WDE.PacketViewer.Extraction.Formations;
using WDE.PacketViewer.Extraction.Verification;
using WDE.PacketViewer.Mcp.SniffEvents;
using WowPacketParser.Proto;

namespace WDE.PacketViewer.Test.Extraction;

public class WalkCompanionTests
{
    private static WalkCompanion With(string guid, string other, FormationOffset offset, bool hasSpawn = false) => new(guid, new SniffedObject
    {
        Guid = new UniversalGuid { Entry = 9 }, GuidString = other, Map = 0, DatabaseCreature = hasSpawn ? Substitute.For<ICreature>() : null,
        Sightings = { new Sighting(0, new SniffObjectInfo { Entry = 9 }) }
    }, offset, 100);

    [TestCase(3, 0, true, Description = "the other one is in front")]
    [TestCase(-3, 0, false)]
    [TestCase(0.5f, 2, false, Description = "side by side: only one of the two follows")]
    public void OneOfTwoNewOnesFollows(float ahead, float left, bool follows)
    {
        Assert.That(With("a", "b", new FormationOffset(ahead, left)).IsFollower, Is.EqualTo(follows));
        Assert.That(With("b", "a", new FormationOffset(-ahead, -left)).IsFollower, Is.EqualTo(!follows));
    }

    [Test]
    public void ItFollowsTheOneWhichHasASpawn()
    {
        var companion = With("a", "b", new FormationOffset(-3, 0), hasSpawn: true);
        Assert.That(companion.IsFollower);
        Assert.That(companion.Describe(true), Does.Contain("3 yd in front of it").And.Contain("so it gets none"));
    }
}
