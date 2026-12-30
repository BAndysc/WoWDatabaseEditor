using System.Linq;
using NUnit.Framework;
using WDE.PacketViewer.Extraction;
using WDE.PacketViewer.Mcp.SniffEvents;
using WDE.PacketViewer.Utils;
using WowPacketParser.Proto;

namespace WDE.PacketViewer.Test.Utils;

public class ShardTests
{
    private const string Gadrin = "0x203AE00020031D000034BA00001B26FB", Copy = "0x203ADC0020031D0000230D00001B2FAD", Neighbour = "0x203ADC0020031D4000230D00001B2FAE";
    private const string OldClient = "0xF1300000BEEF0001";

    private static UniversalGuid Guid(string guid) => guid.TryParseGuid(1, UniversalHighGuid.Creature, out var parsed) ? parsed!.Value : default;

    [Test]
    public void TheGuidTellsTheShard()
    {
        Assert.That(Shard.Of(Guid(Gadrin)), Is.EqualTo(new Shard(3768, 13498)));
        Assert.That(Shard.Of(Guid(Neighbour)), Is.EqualTo(Shard.Of(Guid(Copy))));
        Assert.That(Shard.Of(Guid(OldClient)), Is.Null);
    }

    [TestCase(Copy, Neighbour, true)]
    [TestCase(Gadrin, Copy, false, Description = "the same one in two copies of the world")]
    public void OnlyInOneShardTwoAreThereTogether(string a, string b, bool together) => Assert.That(SniffExtractionContext.Overlap(Unit(a), Unit(b)), Is.EqualTo(together));

    private static SniffedObject Unit(string guid)
    {
        var unit = new SniffedObject { Guid = Guid(guid), GuidString = guid, Map = 1 };
        unit.Sightings.Add(new Sighting(0, new SniffObjectInfo { FirstPacket = 1, LastPacket = 9 }));
        return unit;
    }

    [TestCase("aaa", "bb", true)]
    [TestCase("a", "bb", false, Description = "one can vanish on its own")]
    [TestCase("aaa", "b", false, Description = "a visitor of another shard")]
    [TestCase("aaa", "ab", false, Description = "the player is still there")]
    [TestCase("ab", "cc", false)]
    public void AllVanishAndOthersCome(string gone, string came, bool isChange) => Assert.That(ShardChangeFinder.Left(Shards(gone), Shards(came)), Is.EqualTo(isChange ? new Shard(gone[0], 0) : (Shard?)null));

    private static Shard[] Shards(string of) => [.. of.Select(c => new Shard(c, 0))];
}
