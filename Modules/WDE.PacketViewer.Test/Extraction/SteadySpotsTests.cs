using NUnit.Framework;
using WDE.PacketViewer.Extraction;
using WDE.PacketViewer.Mcp.SniffEvents;
using WowPacketParser.Proto;

namespace WDE.PacketViewer.Test.Extraction;

public class SteadySpotsTests
{
    private const uint Soldier = 5, Healer = 6;

    private static SniffedObject Seen(uint entry, float x, string guid) => new()
    {
        Guid = new UniversalGuid { Entry = entry }, GuidString = guid, Map = 0,
        Sightings = { new Sighting(0, new SniffObjectInfo { Entry = entry, FirstPacket = 0, LastPacket = 10, FirstPosition = [x, 0, 0] }) }
    };

    [TestCase(Soldier, 100, true)]
    [TestCase(Soldier, 102, false, Description = "beside it")]
    [TestCase(Healer, 100, false, Description = "somebody else")]
    public void WhoBeginsWhereAnotherOneStoodIsAtHome(uint other, float x, bool isHome)
    {
        var runs = Seen(Soldier, 100, "runs");
        Assert.That(new SteadySpots([runs, Seen(other, x, "stands")]).IsHomeOf(runs), Is.EqualTo(isHome));
    }

    [Test]
    public void OneAloneTellsNothing()
    {
        var alone = Seen(Soldier, 100, "alone");
        Assert.That(new SteadySpots([alone]).IsHomeOf(alone), Is.False);
    }
}
