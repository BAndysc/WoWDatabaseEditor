using System.Linq;
using NUnit.Framework;
using WDE.PacketViewer.Extraction.Movement;
using WDE.PacketViewer.Mcp.SniffEvents;
using WowPacketParser.Proto;

namespace WDE.PacketViewer.Test.Extraction;

public class CommonDepartureTests
{
    private const uint Engineer = 25276, Smith = 25275;

    private static SniffEvent Move(int packet, long time, uint entry = Engineer) =>
        new() { Type = SniffEventType.Move, Packet = packet, TimeMs = time, Entry = entry, Guid = $"{entry} {packet}", ObjectType = UniversalHighGuid.Creature };

    [TestCase(5, 20, Engineer, 4)]
    [TestCase(3, 20, Engineer, 0, Description = "two or three walk together")]
    [TestCase(5, 2000, Engineer, 0, Description = "each goes when it wants")]
    [TestCase(5, 20, Smith, 0, Description = "others")]
    public void WhoIsCalledHasNoPath(int count, int laterMs, uint entry, int others)
    {
        SniffEvent[] events = [Move(1, 0), Move(100, 50_000), .. Enumerable.Range(1, count - 1).Select(i => Move(100 + i, 50_000 + i * laterMs, entry))];
        var found = CommonDeparture.Find(events, Engineer, $"{Engineer} 100", 100);
        Assert.That(found, Is.EqualTo(others == 0 ? (CommonDeparture?)null : new CommonDeparture(others, 100)));
    }
}
