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

        SniffedObject Unit(string guid) => RunsAfterSpawnTests.Unit(guid, spawned, 0, startsAt, 50);
    }

    [TestCase(3, true, 3, true, Description = "it stands where the others came from")]
    [TestCase(60, true, 0, false, Description = "it lives there")]
    [TestCase(3, false, 3, true, Description = "nobody saw it appear")]
    public void WhereTheOthersComeFromNobodyLives(float x, bool spawned, int others, bool isOnTheWay)
    {
        var standing = Unit("standing", spawned, x);
        List<SniffedObject> all = [standing, .. Enumerable.Range(0, 3).Select(i => Unit($"{i}", true, 0, 0, 50 + i)), Unit("late", true, 100, 100, 50)];
        var arrivals = new Arrivals(all);
        Assert.That(arrivals.CountFrom(standing), Is.EqualTo(others));
        Assert.That(arrivals.Contains(standing), Is.EqualTo(isOnTheWay));
        Assert.That(arrivals.Contains(all[1]), Is.True);
    }

    /// <param name="guid">of the creature</param>
    /// <param name="spawned">it appeared in sight</param>
    /// <param name="x">where it was first</param>
    /// <param name="way">where it went, empty = it stood</param>
    private static SniffedObject Unit(string guid, bool spawned, float x, params float[] way)
    {
        var unit = new SniffedObject { Guid = new UniversalGuid(), GuidString = guid, Map = 0 };
        unit.Add(new Sighting(0, new SniffObjectInfo { Guid = guid, Entry = 1, ObjectType = UniversalHighGuid.Creature, Spawned = spawned, FirstPosition = [x, 0, 0] }), new PlayerPhases([]));
        if (way.Length == 0)
            return unit;
        var track = new MovementTrack();
        track.Points.AddRange(way.Select(to => new TrackPoint(new Vector3(to, 0, 0))));
        unit.Tracks.Add(track);
        return unit;
    }
}
