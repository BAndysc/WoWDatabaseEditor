using System.Linq;
using System.Numerics;
using NUnit.Framework;
using WDE.PacketViewer.Extraction;
using WowPacketParser.Proto;

namespace WDE.PacketViewer.Test.Extraction;

public class SourcePointsTests
{
    private const uint Pirate = 5, Captain = 6;

    private static SeenPlace Seen(uint entry, float x) => new(new Vector3(x, 0, 0), [new SniffedObject { Guid = new UniversalGuid { Entry = entry }, GuidString = $"{entry}/{x}", Map = 1 }]);

    [Test]
    public void ManyOnOnePointAreToldOnce()
    {
        SeenPlace[] places = [Seen(Pirate, 0), Seen(Captain, 0), Seen(Pirate, 0.05f), Seen(Pirate, 40), Seen(Pirate, 0), Seen(Pirate, 40)];
        var points = new SourcePoints(places);
        Assert.That(places.Select(p => points.Of(p) != null), Is.EqualTo(new[] { true, false, true, false, true, false }));
        Assert.That(points.Of(places[4]), Is.SameAs(points.Of(places[0])));
        Assert.That(points.Of(places[0])!.Seen, Is.EqualTo(3));
    }
}
