using System.Collections.Generic;
using System.Linq;
using NSubstitute;
using NUnit.Framework;
using WDE.Common.DBC;
using WDE.PacketViewer.Extraction;
using WDE.PacketViewer.Mcp.SniffEvents;
using WDE.PacketViewer.Processing.Processors;
using WDE.PacketViewer.Processing.Processors.Utils;
using WDE.PacketViewer.Utils;
using WowPacketParser.Proto;

namespace WDE.PacketViewer.Test.Extraction;

public class ShortStopsTests
{
    private const uint Entry = 4021;

    [TestCase(5, 3, true)]
    [TestCase(60, 3, false, Description = "seen for long")]
    [TestCase(5, 1, false, Description = "the others stand, too")]
    [TestCase(null, 3, false, Description = "it never went out of sight")]
    public void WhoStoodShortlyCanWalkLikeTheOthers(int? seconds, int walking, bool isStop)
    {
        var sniff = new SniffEventCollector(Substitute.For<IWaypointProcessor>(), Substitute.For<IChatEmoteSoundProcessor>(), Substitute.For<IRandomMovementDetector>(),
            Substitute.For<IDespawnDetector>(), Substitute.For<ISpellCastProcessor>(), Substitute.For<IAuraSlotTracker>(), Substitute.For<IUpdateObjectFollower>(),
            Substitute.For<IPlayerGuidFollower>(), Substitute.For<IUnitPositionFollower>(), Substitute.For<IMapAreaStore>());
        sniff.Events.Add(new SniffEvent { Type = SniffEventType.InRange, Guid = "it", TimeMs = 0 });
        if (seconds is { } until)
            sniff.Events.Add(new SniffEvent { Type = SniffEventType.OutOfRange, Guid = "it", TimeMs = until * 1000 });
        sniff.Events.Add(new SniffEvent { Type = SniffEventType.InRange, Guid = "another", TimeMs = 600_000 });
        var it = Creature("it", 0);
        List<SniffedObject> all = [it, .. Enumerable.Range(0, 4).Select(i => Creature($"other{i}", i < walking ? 2 : 0))];
        Assert.That(new ShortStops([sniff], all).Find(new SeenPlace(default, [it])), Is.EqualTo(isStop ? seconds : null));
    }

    private static SniffedObject Creature(string guid, int moves) => new()
    {
        Guid = new UniversalGuid { Entry = Entry, Type = UniversalHighGuid.Creature }, GuidString = guid, Map = 1, Moves = moves, Sightings = { new Sighting(0, new SniffObjectInfo()) }
    };
}
