using System.Numerics;
using NUnit.Framework;
using WDE.PacketViewer.Extraction;
using WDE.PacketViewer.Mcp.SniffEvents;
using WowPacketParser.Proto;

namespace WDE.PacketViewer.Test.Extraction;

public class OccupiedSpotsTests
{
    private const uint Man = 5, Woman = 6;

    private static SniffedObject Seen(uint entry, float x, int first = 0, int last = 10) => new()
    {
        Guid = new UniversalGuid { Entry = entry }, GuidString = $"{entry}/{x}", Map = 0,
        Sightings = { new Sighting(0, new SniffObjectInfo { Entry = entry, FirstPacket = first, LastPacket = last, FirstPosition = [x, 0, 0] }) }
    };

    [TestCase(Woman, 100, 0, true)]
    [TestCase(Woman, 100.9f, 0, false, Description = "it stood beside the spot")]
    [TestCase(Woman, 100, 20, false, Description = "at another time")]
    [TestCase(Man, 100, 0, false, Description = "the closest one of the same entry gets the spawn anyway")]
    public void WhoStandsOnTheSpotTakesItFromTheOneBeside(uint stander, float x, int first, bool isTaken)
    {
        var walker = Seen(Man, 109);
        var occupied = new OccupiedSpots([walker, Seen(stander, x, first, first + 10)], _ => []);
        Assert.That(occupied.IsTakenFrom(walker, new Vector3(100, 0, 0)), Is.EqualTo(isTaken));
    }

    [Test]
    public void WhoHasASpawnThereTakesNothing()
    {
        var walker = Seen(Man, 109);
        var spot = new Vector3(100, 0, 0);
        Assert.That(new OccupiedSpots([walker, Seen(Woman, 100)], unit => unit.Entry == Woman ? [spot] : []).IsTakenFrom(walker, spot), Is.False);
    }
}
