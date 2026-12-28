using System.Collections.Generic;
using System.Numerics;
using NUnit.Framework;
using WDE.PacketViewer.Extraction;
using WDE.PacketViewer.Extraction.Extractors;
using WDE.PacketViewer.Mcp.SniffEvents;

namespace WDE.PacketViewer.Test.Extraction;

public class PackAndRespawnTests
{
    private static SniffedObject Unit(string guid, int sniff, int first, int last) => new()
    {
        Guid = default, GuidString = guid, Map = 0,
        Sightings = { new Sighting(sniff, new SniffObjectInfo { Guid = guid, FirstPacket = first, LastPacket = last }) }
    };

    [Test]
    public void OnePlaceIsARespawnUnlessBothWereThereAtOnce()
    {
        var left = new List<SniffedObject> { Unit("left", 0, 10, 100) };
        var right = new List<SniffedObject> { Unit("right", 0, 10, 50) };
        var places = new List<(Vector3, List<SniffedObject>)> { (Vector3.Zero, left), (new Vector3(3, 0, 0), right) };

        Assert.That(SpawnExtractor.SamePlace(places, Unit("third", 0, 20, 30), new Vector3(1, 0, 0)), Is.Null, "a third one of the pack");
        Assert.That(SpawnExtractor.SamePlace(places, Unit("respawn", 0, 60, 70), new Vector3(1, 0, 0)), Is.SameAs(right), "only the right one was gone");
        Assert.That(SpawnExtractor.SamePlace(places, Unit("other sniff", 1, 20, 30), new Vector3(1, 0, 0)), Is.SameAs(left));
        Assert.That(SpawnExtractor.SamePlace(places, Unit("far", 0, 200, 210), new Vector3(20, 0, 0)), Is.Null);
    }

    [Test]
    public void RandomLooksOfARespawnAreLeftOut()
    {
        var common = CreatureAddonExtractor.Common(new(null, 1, null, null, null, 5, "10 11 12"), new(null, 1, null, null, 2, 6, "12 10"));
        Assert.That(common, Is.EqualTo(new CreatureAddonExtractor.Difference(null, 1, null, null, null, null, "10 12")));
        Assert.That(CreatureAddonExtractor.Common(new(null, null, null, null, null, null, "10"), new(null, null, null, null, null, null, "")).Any, Is.False);
    }
}
