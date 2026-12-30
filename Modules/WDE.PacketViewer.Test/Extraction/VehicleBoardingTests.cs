using System.Collections.Generic;
using NUnit.Framework;
using WDE.PacketViewer.Extraction;
using WDE.PacketViewer.Mcp.SniffEvents;
using WDE.PacketViewer.Utils;
using WowPacketParser.Proto;

namespace WDE.PacketViewer.Test.Extraction;

public class VehicleBoardingTests
{
    private const uint Bat = 28875, Troll = 28873;

    private static SniffEvent Event(SniffEventType type, long time, string guid, uint entry, string? target = null) =>
        new() { Type = type, TimeMs = time, Guid = guid, Entry = entry, Target = target, ObjectType = UniversalHighGuid.Creature };

    private static SniffObjectInfo Creature(string guid, uint entry, string? summonedBy = null) => new() { Guid = guid, Entry = entry, SummonedBy = summonedBy, ObjectType = UniversalHighGuid.Creature };

    [TestCase(6000, true)]
    [TestCase(5000, false, Description = "it comes with the vehicle")]
    public void WhoGetsOnLaterDoesNotComeWithTheVehicle(long enters, bool isBoarding)
    {
        var found = VehicleRiders.FindBoarding([Event(SniffEventType.Spawn, 0, "troll", Troll), Event(SniffEventType.Spawn, 4500, "bat", Bat), Event(SniffEventType.VehicleEnter, enters, "troll", Troll, "bat")],
            new Dictionary<string, SniffObjectInfo> { ["troll"] = Creature("troll", Troll), ["bat"] = Creature("bat", Bat) });
        Assert.That(found.Contains((Bat, Troll)), Is.EqualTo(isBoarding));
    }

    [Test]
    public void WhoCallsTheVehicleDoesNotComeWithIt()
    {
        var found = VehicleRiders.FindBoarding([], new Dictionary<string, SniffObjectInfo> { ["troll"] = Creature("troll", Troll), ["bat"] = Creature("bat", Bat, "troll") });
        Assert.That(found, Is.EquivalentTo(new[] { (Bat, Troll) }));
    }

    [TestCase(27000, 12, true)]
    [TestCase(500, 12, false, Description = "it comes with the vehicle")]
    [TestCase(27000, 95, false, Description = "it is only seen later than the big vehicle")]
    public void WhoAppearsLaterOnTheVehicleGotOnThere(long appears, float yards, bool isBoarding)
    {
        Assert.That("0x24309898807044000032D6000007437C".TryParseGuid(Bat, UniversalHighGuid.Vehicle, out var parsed), Is.True);
        var ferry = parsed!.Value;
        var vehicle = ferry.ToHexString();
        var rider = Creature("civilian", Troll);
        (rider.RidesOn, rider.FirstPacket, rider.SeenFrom) = (ferry, 7, [new FirstSight(1220, yards)]);
        SniffEvent comes = Event(SniffEventType.InRange, appears, "civilian", Troll);
        comes.Packet = 7;
        var found = VehicleRiders.FindBoarding([Event(SniffEventType.InRange, 0, vehicle, Bat), comes], new Dictionary<string, SniffObjectInfo> { ["civilian"] = rider, [vehicle] = Creature(vehicle, Bat) });
        Assert.That(found.Contains((Bat, Troll)), Is.EqualTo(isBoarding));
    }

    [Test]
    public void WhoIsNotThereWithTheDriverGotOnLater()
    {
        const uint driver = 7;
        Assert.That("0x24309898807044000032D6000007437C".TryParseGuid(Bat, UniversalHighGuid.Vehicle, out var ferry), Is.True);
        var on = ferry!.Value;
        var vehicle = on.ToHexString();
        var objects = new Dictionary<string, SniffObjectInfo> { [vehicle] = Creature(vehicle, Bat), ["driver"] = Creature("driver", driver), ["civilian"] = Creature("civilian", Troll) };
        objects["driver"].RidesOn = objects["civilian"].RidesOn = ferry;
        var found = VehicleRiders.FindBoarding([Event(SniffEventType.InRange, 0, vehicle, Bat), Event(SniffEventType.InRange, 10, "driver", driver), Event(SniffEventType.InRange, 27000, "civilian", Troll)], objects);
        Assert.That(found, Is.EquivalentTo(new[] { (Bat, Troll) }));
    }
}
