using System.Linq;
using NUnit.Framework;
using WDE.PacketViewer.Extraction;
using WDE.PacketViewer.Mcp.SniffEvents;

namespace WDE.PacketViewer.Test.Extraction;

public class VisitingCreaturesTests
{
    private static SniffedObject Creature(int? despawn, bool died = false)
    {
        var info = new SniffObjectInfo { FirstPacket = 1, LastPacket = 9, DespawnPacket = despawn };
        if (died)
            info.EventCounts.Increase(SniffEventType.Death);
        return new SniffedObject { Guid = default, GuidString = "", Map = 0, Sightings = { new Sighting(0, info) } };
    }

    [TestCase(3, 2, 0, true)]
    [TestCase(3, 4, 0, false, Description = "most stay")]
    [TestCase(2, 0, 0, false, Description = "too few")]
    [TestCase(0, 0, 5, false, Description = "corpses disappear")]
    public void VisitorsLeaveAlive(int left, int stay, int corpses, bool visit)
    {
        var all = Enumerable.Repeat(0, left).Select(_ => Creature(5)).Concat(Enumerable.Repeat(0, stay).Select(_ => Creature(null)))
            .Concat(Enumerable.Repeat(0, corpses).Select(_ => Creature(5, died: true)));
        Assert.That(new VisitingCreatures(all).Of(0), visit ? Is.EqualTo(new Visits(left, left + stay)) : Is.Null);
    }
}
