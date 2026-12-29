using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using NUnit.Framework;
using WDE.PacketViewer.Extraction;
using WDE.PacketViewer.Extraction.Movement;
using WDE.PacketViewer.Mcp.SniffEvents;
using WowPacketParser.Proto;

namespace WDE.PacketViewer.Test.Extraction;

public class RunsAfterSpawnTests
{
    [TestCase(2, true, 0, 0, true)]
    [TestCase(1, true, 0, 0, false, Description = "one can be the first lap of a patrol")]
    [TestCase(1, true, 0, 3, true, Description = "others of the entry do the same from other places")]
    [TestCase(2, false, 0, 9, false, Description = "they were there already")]
    [TestCase(2, true, 30, 0, false, Description = "they were seen starting elsewhere")]
    public void WhoAppearsAndGoesOnceHasNoPatrol(int units, bool spawned, float startsAt, int others, bool isRun)
    {
        var path = new PatrolPath { Shape = PatrolShape.Partial, Points = [], Reason = "", Confidence = ExtractionConfidence.Low };
        List<SniffedObject> same = [.. Enumerable.Range(0, units).Select(i => Unit($"{i}"))];
        Assert.That(RunsAfterSpawn.Are(same, path, [.. same, .. Enumerable.Range(0, others).Select(i => Unit($"other {i}"))]), Is.EqualTo(isRun));

        SniffedObject Unit(string guid)
        {
            var unit = new SniffedObject { Guid = new UniversalGuid(), GuidString = guid, Map = 0 };
            unit.Add(new Sighting(0, new SniffObjectInfo { Guid = guid, Entry = 1, ObjectType = UniversalHighGuid.Creature, Spawned = spawned, FirstPosition = [0, 0, 0] }), new PlayerPhases([]));
            var track = new MovementTrack();
            track.Points.AddRange([new TrackPoint(new Vector3(startsAt, 0, 0)), new TrackPoint(new Vector3(50, 0, 0))]);
            unit.Tracks.Add(track);
            return unit;
        }
    }
}
