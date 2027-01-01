using System.Linq;
using NUnit.Framework;
using WDE.PacketViewer.Extraction;
using WDE.PacketViewer.Extraction.Movement;
using WDE.PacketViewer.Mcp.SniffEvents;

namespace WDE.PacketViewer.Test.Extraction;

public class KnownPathTests
{
    private static readonly float[] Whole = [0, 20, 40, 60, 80, 100];

    [TestCase(PatrolShape.Partial, new float[] { 20, 40 }, 0u, 0u, true, Description = "a part of the known path")]
    [TestCase(PatrolShape.Partial, new float[] { 20, 160 }, 0u, 0u, false, Description = "it goes on where the known one ends")]
    [TestCase(PatrolShape.BackAndForth, new float[] { 0, 50, 100 }, 0u, 0u, true, Description = "the same with fewer points")]
    [TestCase(PatrolShape.BackAndForth, new float[] { 0, 40 }, 0u, 0u, false, Description = "it turns earlier")]
    [TestCase(PatrolShape.BackAndForth, new float[] { 0, 50, 100 }, 5000u, 0u, false, Description = "it waits, and never does in the database")]
    [TestCase(PatrolShape.BackAndForth, new float[] { 0, 50, 100 }, 5000u, 4000u, true)]
    public void ASeenPartDoesNotReplaceTheKnownPath(PatrolShape shape, float[] seen, uint wait, uint knownWait, bool isKnown)
    {
        var points = seen.Select(x => new TrackPoint(new System.Numerics.Vector3(x, 0, 0), wait)).ToList();
        var path = new PatrolPath { Shape = shape, Confidence = ExtractionConfidence.High, Points = points, Reason = "" };
        var known = Whole.Select((x, i) => new SpawnPathPoint((uint)i, new System.Numerics.Vector3(x, 0, 0), false, WaitMs: knownWait)).ToList();

        Assert.That(PathOwner.IsInDatabase(path, points, known), Is.EqualTo(isKnown));
    }

    [Test]
    public void WhoFallsFromTheSkyLivesWhereItLands()
    {
        var corpse = new SniffObjectInfo { FirstPosition = [1, 2, 180], LandedAt = [1, 2, 55] };
        Assert.That(corpse.HomePosition, Is.EqualTo(new float[] { 1, 2, 55 }));

        corpse.DeathPacket = 7;
        Assert.That(corpse.HomePosition, Is.EqualTo(new float[] { 1, 2, 180 }), "shot down");
    }
}
