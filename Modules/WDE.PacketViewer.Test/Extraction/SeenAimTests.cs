using System.Linq;
using System.Numerics;
using NUnit.Framework;
using WDE.PacketViewer.Extraction;
using WDE.PacketViewer.Extraction.Combat;
using WDE.PacketViewer.Extraction.Movement;
using WDE.PacketViewer.Extraction.Verification;
using WDE.PacketViewer.Mcp.SniffEvents;
using WowPacketParser.Proto;

namespace WDE.PacketViewer.Test.Extraction;

public class SeenAimTests
{
    private static SniffedObject Catapult(float walks)
    {
        var track = new MovementTrack { Points = { new TrackPoint(new Vector3(walks, 0, 0)) } };
        return new SniffedObject
        {
            Guid = new UniversalGuid(), GuidString = "a", Map = 0, Tracks = { track },
            Sightings = { new Sighting(0, new SniffObjectInfo { Guid = "a", FirstPosition = [0, 0, 0], FirstOrientation = 0 }) }
        };
    }

    private static SeenAim? Of(float walks, params float[] distances) => SeenAim.Of([.. distances.Select(d => new AimedCast("a", new Vector3(d, 0, 0)))], [Catapult(walks)]);

    [Test]
    public void AShotLandsFarInFront() => Assert.That(Of(0, 80, 156, -90, 100), Is.EqualTo(new SeenAim(new TimeRange(80, 156), 75, 4)));

    [TestCase(0, 80, 156, Description = "too few")]
    [TestCase(0, 2, 80, 156, Description = "also at its own place")]
    [TestCase(50, 80, 90, 156, Description = "where it was is not known")]
    public void NothingIsTold(float walks, params float[] distances) => Assert.That(Of(walks, distances), Is.Null);
}
