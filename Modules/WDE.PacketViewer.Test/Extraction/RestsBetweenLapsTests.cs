using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using WDE.PacketViewer.Extraction;
using WDE.PacketViewer.Extraction.Movement;
using WDE.PacketViewer.Mcp.SniffEvents;
using WowPacketParser.Proto;

namespace WDE.PacketViewer.Test.Extraction;

public class RestsBetweenLapsTests
{
    private const uint Entry = 34886;

    [TestCase(1, true, false, Description = "somebody can have disturbed it")]
    [TestCase(3, true, true)]
    [TestCase(3, false, false, Description = "these sit in their nests, others go around")]
    public void BirdsWhichLandDoNotCircleForEver(int birds, bool circle, bool isTold)
    {
        var sniff = SceneDoubtsTests.NewSniff();
        var creatures = new List<SniffedObject>();
        for (int i = 0; i < birds; ++i)
        {
            var guid = $"bird{i}";
            sniff.Events.Add(new SniffEvent { Type = SniffEventType.StandState, Guid = guid, Packet = 10 * i + 1, TimeMs = 1000, Id = 1 });
            sniff.Events.Add(new SniffEvent { Type = SniffEventType.StandState, Guid = guid, Packet = 10 * i + 2, TimeMs = 21_000 + 1000 * i, Id = 0 });
            var bird = new SniffedObject { Guid = new UniversalGuid { Entry = Entry }, GuidString = guid, Map = 0 };
            bird.Add(new Sighting(0, new SniffObjectInfo { Guid = guid, Entry = Entry, ObjectType = UniversalHighGuid.Creature, FirstPosition = [0, 0, 0] }), new PlayerPhases([]));
            if (circle)
                bird.Tracks.Add(new MovementTrack { IsCyclic = true });
            creatures.Add(bird);
        }

        var rest = new RestsBetweenLaps([sniff], creatures).Of(Entry);

        Assert.That(rest?.Creatures, Is.EqualTo(isTold ? birds : null));
        if (isTold)
            Assert.That((rest!.Value.SatFor!.Value.Min, rest.Value.SatFor.Value.Max), Is.EqualTo((20_000, 22_000)));
    }
}
