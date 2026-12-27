using System.Numerics;
using NUnit.Framework;
using WDE.SniffRenderer.Rendering;
using WowPacketParser.Proto;

namespace WDE.MapSpawns.Test;

public class SniffPlacementTests
{
    [Test]
    public void StayingOnTheGroundKeepsTheWayBlended()
    {
        var obj = new SniffObject();
        obj.SetTransport(0, default);
        obj.AddPosition(0, new Vector3(0, 0, 0));
        obj.SetTransport(1000, default);
        obj.AddPosition(1000, new Vector3(10, 0, 0));
        Assert.That(obj.Position.GetValueAt(500).X, Is.EqualTo(5).Within(0.01f));
    }

    [Test]
    public void GettingOnATransportIsNotBlended()
    {
        var ship = new UniversalGuid { Type = UniversalHighGuid.Transport, Entry = 7 };
        var obj = new SniffObject();
        obj.AddPosition(0, new Vector3(0, 0, 0));
        obj.SetTransport(1000, ship);
        obj.AddPosition(1000, new Vector3(10, 0, 0));
        Assert.That(obj.Position.GetValueAt(500).X, Is.EqualTo(0).Within(0.01f));
        Assert.That(obj.Transport.LastValue == ship);
        Assert.That(default(UniversalGuid) == default(UniversalGuid));
        obj.SetTransport(2000, ship);
        obj.AddPosition(2000, new Vector3(20, 0, 0));
        Assert.That(obj.Position.GetValueAt(1500).X, Is.EqualTo(15).Within(0.01f));
    }
}
