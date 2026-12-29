using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using NSubstitute;
using NUnit.Framework;
using WDE.Common.Database;
using WDE.PacketViewer.Extraction;
using WDE.PacketViewer.Extraction.Extractors;
using WDE.PacketViewer.Mcp.SniffEvents;

namespace WDE.PacketViewer.Test.Extraction;

[FixtureLifeCycle(LifeCycle.InstancePerTestCase)]
public class CrowdedPlacesTests
{
    private readonly List<SniffEvent> events = [];
    private readonly List<SniffedObject> seen = [];

    private SniffedObject Unit(string guid, float x, int first, int last, int? death = null)
    {
        if (death is { } packet)
            events.Add(new SniffEvent { Type = SniffEventType.Death, Guid = guid, Packet = packet });
        var unit = new SniffedObject
        {
            Guid = default, GuidString = guid, Map = 0,
            Sightings = { new Sighting(0, new SniffObjectInfo { FirstPacket = first, LastPacket = last, FirstPosition = [x, 0, 0] }) }
        };
        seen.Add(unit);
        return unit;
    }

    private SeenCrowd? Find(int spawns, SniffedObject unit, float x)
    {
        var database = Enumerable.Range(0, spawns).Select(i =>
        {
            var spawn = Substitute.For<ICreature>();
            spawn.X.Returns(i);
            return spawn;
        }).ToList();
        return new CrowdedPlaces([events], seen, new Dictionary<uint, IReadOnlyList<ICreature>> { [0] = database }).Find(new SeenPlace(new Vector3(x, 0, 0), [unit]));
    }

    [TestCase(4, 4, Description = "as many as the database has")]
    [TestCase(3, null, Description = "one more than the database has, but these are too few to be a crowd")]
    public void NoneIsMissing(int spawns, int? atOnce)
    {
        for (var i = 0; i < 3; ++i)
            Unit($"{i}", i, 0, 100);
        Assert.That(Find(spawns, Unit("new", 10, 50, 90), 10)?.AtOnce, Is.EqualTo(atOnce));
    }

    [TestCase(null, false, Description = "five at once")]
    [TestCase(40, true, Description = "one of them was dead already")]
    public void ADeadOneDoesNotCount(int? death, bool isKnown)
    {
        for (var i = 0; i < 4; ++i)
            Unit($"{i}", i, 0, 100, i == 0 ? death : null);
        Assert.That(Find(4, Unit("new", 10, 50, 90), 10) != null, Is.EqualTo(isKnown));
    }

    [Test]
    public void OthersFarAwayAreNotAround()
    {
        for (var i = 0; i < 8; ++i)
            Unit($"{i}", 500, 0, 100);
        Assert.That(Find(4, Unit("new", 10, 50, 90), 10), Is.EqualTo(new SeenCrowd(1, 4)));
    }
}
