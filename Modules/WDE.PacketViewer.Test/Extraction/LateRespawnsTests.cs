using System.Linq;
using NSubstitute;
using NUnit.Framework;
using WDE.Common.Database;
using WDE.PacketViewer.Extraction;
using WDE.PacketViewer.Mcp.SniffEvents;
using WowPacketParser.Proto;

namespace WDE.PacketViewer.Test.Extraction;

public class LateRespawnsTests
{
    private const uint Entry = 5;
    private const int RespawnSeconds = 100;

    private static SniffedObject Unit(string guid, uint entry, float x, bool isSpawn)
    {
        var spawn = Substitute.For<ICreature>();
        spawn.Respawn.Returns(new RespawnTime(RespawnSeconds));
        spawn.X.Returns(x);
        return new SniffedObject
        {
            Guid = new UniversalGuid { Entry = entry, Type = UniversalHighGuid.Creature }, GuidString = guid, Map = 0, DatabaseCreature = isSpawn ? spawn : null,
            Sightings = { new Sighting(0, new SniffObjectInfo { FirstPosition = [x, 0, 0] }) }
        };
    }

    [TestCase(300, null, 5, true)]
    [TestCase(300, 400, 5, true, Description = "it comes later")]
    [TestCase(300, 90, 5, false, Description = "it comes in time")]
    [TestCase(120, null, 5, false, Description = "servers can add some time")]
    [TestCase(300, null, 50, false, Description = "the one in sight is far away")]
    public void APlaceWhichStaysEmptyIsFound(int inSightUntil, int? back, float distance, bool isFound)
    {
        SniffEvent[] events =
        [
            new() { Type = SniffEventType.Spawn, Guid = "gone", TimeMs = 0 }, new() { Type = SniffEventType.Spawn, Guid = "watcher", TimeMs = 0 }, new() { Type = SniffEventType.Despawn, Guid = "gone", TimeMs = 1000 },
            .. back is { } at ? new SniffEvent[] { new() { Type = SniffEventType.InRange, Guid = "new", TimeMs = 1000 + at * 1000 } } : [],
            new() { Type = SniffEventType.OutOfRange, Guid = "watcher", TimeMs = 1000 + inSightUntil * 1000 }
        ];
        var found = LateRespawns.Find([[.. events.OrderBy(e => e.TimeMs)]], [Unit("gone", Entry, 0, true), Unit("new", Entry, 0, true), Unit("watcher", Entry + 1, distance, false)]);
        Assert.That(found.Select(l => (l.AtLeastSeconds, l.AtMostSeconds)), Is.EqualTo(isFound ? [(inSightUntil, back)] : System.Array.Empty<(int, int?)>()));
    }

    [TestCase(SniffEventType.Despawn, 50, 400, Description = "it stays longer than nobody looks")]
    [TestCase(SniffEventType.Despawn, 80, null, Description = "it can come and go while nobody looks")]
    [TestCase(SniffEventType.Death, 80, 400, Description = "it would stay")]
    public void WhoLeavesOnItsOwnCanComeWhileNobodyLooks(SniffEventType end, int away, int? atLeast)
    {
        const int stays = 60, left = 100;
        SniffEvent[] events =
        [
            new() { Type = SniffEventType.Spawn, Guid = "watcher", TimeMs = 0 }, new() { Type = SniffEventType.Spawn, Guid = "gone", TimeMs = 1000 }, new() { Type = end, Guid = "gone", TimeMs = 1000 + stays * 1000 },
            new() { Type = SniffEventType.OutOfRange, Guid = "watcher", TimeMs = 1000 + (stays + left) * 1000 }, new() { Type = SniffEventType.InRange, Guid = "watcher", TimeMs = 1000 + (stays + left + away) * 1000 },
            new() { Type = SniffEventType.OutOfRange, Guid = "watcher", TimeMs = 1000 + (stays + 400) * 1000 }
        ];
        Assert.That(LateRespawns.Find([events], [Unit("gone", Entry, 0, true), Unit("watcher", Entry + 1, 5, false)]).Select(l => (int?)l.AtLeastSeconds).SingleOrDefault(), Is.EqualTo(atLeast));
    }
}
