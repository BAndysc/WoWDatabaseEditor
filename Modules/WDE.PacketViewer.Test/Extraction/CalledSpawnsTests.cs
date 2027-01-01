using System.Collections.Generic;
using NUnit.Framework;
using WDE.PacketViewer.Extraction.Drafts;
using WDE.PacketViewer.Mcp.SniffEvents;
using WowPacketParser.Proto;

namespace WDE.PacketViewer.Test.Extraction;

public class CalledSpawnsTests
{
    private const uint Mylra = 44956, Banner = 83934;

    private static SniffEvent Use(int packet, long time) => new() { Packet = packet, TimeMs = time, Type = SniffEventType.PlayerUseItem, Spell = Banner };
    private static SniffEvent Spawn(int packet, long time, uint entry = Mylra) => new() { Packet = packet, TimeMs = time, Type = SniffEventType.Spawn, Guid = $"{packet}", Entry = entry, ObjectType = UniversalHighGuid.Creature };

    private static IReadOnlyDictionary<uint, int> Find(params SniffEvent[] events) => CalledSpawns.Find(events, new HashSet<uint> { Mylra }, SceneTrigger.Of(Use(0, 0))!);

    [Test]
    public void WhoOnlyComesWithTheBannerIsCalled() =>
        Assert.That(Find(Use(1, 0), Spawn(2, 0), Spawn(3, 100), Use(4, 90_000), Spawn(5, 90_200), Spawn(6, 95_000, entry: 1)), Is.EquivalentTo(new Dictionary<uint, int> { [Mylra] = 2 }));

    [Test]
    public void WhoIsClickedWasThereBefore()
    {
        SniffEvent Click(int packet, long time) => new() { Packet = packet, TimeMs = time, Type = SniffEventType.PlayerSpellClick, Entry = Mylra, Guid = "1", ObjectType = UniversalHighGuid.Creature };
        Assert.That(CalledSpawns.Find([Click(1, 0), Spawn(2, 0), Click(3, 90_000), Spawn(4, 90_200)], new HashSet<uint> { Mylra }, SceneTrigger.Of(Click(0, 0))!), Is.Empty);
    }

    [Test]
    public void OnceCanBeARespawn() => Assert.That(Find(Use(1, 0), Spawn(2, 0), Spawn(3, 100)), Is.Empty);

    /// <summary>The spell only sends an event to a script of the server.</summary>
    [TestCase(0, 1)]
    [TestCase(700, 0)]
    public void OnceIsEnoughInTheMomentOfASignal(long time, int found) =>
        Assert.That(CalledSpawns.Find([Use(1, 0), Spawn(2, time)], new HashSet<uint> { Mylra }, SceneTrigger.Of(Use(0, 0))!, true), Has.Count.EqualTo(found));

    [TestCase(95_000, 1, Description = "one more in the same battle")]
    [TestCase(300_000, 0)]
    public void WhoAlsoComesAloneIsNotCalled(long time, int found) => Assert.That(Find(Use(1, 0), Spawn(2, 0), Use(4, 90_000), Spawn(5, 90_200), Spawn(6, time)), Has.Count.EqualTo(found));

    [Test]
    public void WhoCameBeforeIsNotCalled() => Assert.That(Find(Spawn(1, 0), Use(2, 10_000), Spawn(3, 10_000), Use(4, 90_000), Spawn(5, 90_200)), Is.Empty);
}
