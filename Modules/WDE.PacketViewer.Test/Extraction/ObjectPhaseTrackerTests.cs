using System.Collections.Generic;
using NUnit.Framework;
using WDE.PacketViewer.Extraction.Phases;

namespace WDE.PacketViewer.Test.Extraction;

public class ObjectPhaseTrackerTests
{
    [Test]
    public void ObjectsOfAPhase()
    {
        var tracker = new ObjectPhaseTracker<string>();
        tracker.Appeared("always", 1000);
        tracker.PhasesChanged(5000, new List<uint> { 7, 8 }, null);
        tracker.Appeared("phased", 5050);
        tracker.Appeared("later", 9000);
        Assert.That(tracker.PhasesOf("phased"), Is.EqualTo(new uint[] { 7, 8 }));
        // it goes with only one of them
        tracker.PhasesChanged(20000, null, new List<uint> { 8 });
        tracker.Left("phased", 20050);
        Assert.That(tracker.PhasesOf("phased"), Is.EqualTo(new uint[] { 8 }));
        Assert.That(tracker.PhasesOf("always"), Is.Null);
        Assert.That(tracker.PhasesOf("later"), Is.Null);
    }

    [Test]
    public void AnObjectWhichStaysWithoutThePhaseIsNotOfIt()
    {
        var tracker = new ObjectPhaseTracker<string>();
        tracker.PhasesChanged(5000, new List<uint> { 7 }, null);
        tracker.Appeared("chance", 5050);
        tracker.PhasesChanged(20000, null, new List<uint> { 7 });
        tracker.Left("chance", 60000);
        Assert.That(tracker.PhasesOf("chance"), Is.Null);
    }
}
