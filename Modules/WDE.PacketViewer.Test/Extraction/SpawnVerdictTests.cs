using NUnit.Framework;
using WDE.PacketViewer.Extraction;
using WDE.PacketViewer.Extraction.Movement;
using WowPacketParser.Proto;
using WDE.PacketViewer.Mcp.SniffEvents;

namespace WDE.PacketViewer.Test.Extraction;

public class SpawnVerdictTests
{
    [Test]
    public void ALaterReasonNeverMakesItMoreLikely()
    {
        var verdict = new SpawnVerdict();
        Assert.That(verdict.Confidence, Is.EqualTo(ExtractionConfidence.High));
        verdict.AtMost(ExtractionConfidence.Low, "a");
        verdict.AtMost(ExtractionConfidence.Medium, "b");
        Assert.That(verdict.IsDoubtful);
        Assert.That(verdict.Notes, Is.EqualTo(new[] { "a", "b" }));
    }

    [Test]
    public void EachSmallReasonIsOneStep()
    {
        var verdict = new SpawnVerdict();
        verdict.Lower("a");
        Assert.That(verdict.Confidence, Is.EqualTo(ExtractionConfidence.Medium));
        verdict.Lower("b");
        verdict.Lower("c");
        Assert.That(verdict.Confidence, Is.EqualTo(ExtractionConfidence.Low));
    }

    [Test]
    public void TheFewestPhasesOfAllSightingsCount()
    {
        var item = new SniffedObject { Guid = new UniversalGuid(), GuidString = "", Map = 0 };
        Assert.That(SpawnPhases.FoundFor(item), Is.Null);
        item.Sightings.Add(new Sighting(0, new SniffObjectInfo()));
        item.Sightings.Add(new Sighting(1, new SniffObjectInfo { Phases = [5, 6] }));
        item.Sightings.Add(new Sighting(2, new SniffObjectInfo { Phases = [6] }));
        Assert.That(SpawnPhases.FoundFor(item), Is.EqualTo(new uint[] { 6 }));
    }
}
