using System.Collections.Generic;
using System.Linq;
using NSubstitute;
using NUnit.Framework;
using WDE.Common.DBC;
using WDE.PacketViewer.Extraction.Combat;
using WDE.PacketViewer.Extraction.Verification;
using WDE.PacketViewer.Mcp.SniffEvents;
using WDE.PacketViewer.Processing.Processors;
using WDE.PacketViewer.Processing.Processors.Utils;
using WDE.PacketViewer.Utils;
using WowPacketParser.Proto;

namespace WDE.PacketViewer.Test.Extraction;

public class HitLinesTests
{
    private const uint Whip = 78317, Entry = 11915;
    private const int Minute = 60_000;

    private static SniffEvent Event(SniffEventType type, long time) => new() { Packet = (int)time, TimeMs = time, Type = type, Guid = "a", Entry = Entry, ObjectType = UniversalHighGuid.Creature };

    private static HitLines? Find(IEnumerable<SniffEvent> hits, IEnumerable<SniffEvent> events)
    {
        var sniff = new SniffEventCollector(Substitute.For<IWaypointProcessor>(), Substitute.For<IChatEmoteSoundProcessor>(), Substitute.For<IRandomMovementDetector>(),
            Substitute.For<IDespawnDetector>(), Substitute.For<ISpellCastProcessor>(), Substitute.For<IAuraSlotTracker>(), Substitute.For<IUpdateObjectFollower>(),
            Substitute.For<IPlayerGuidFollower>(), Substitute.For<IUnitPositionFollower>(), Substitute.For<IMapAreaStore>());
        sniff.Events.AddRange(hits.Concat(events).OrderBy(e => e.TimeMs));
        return new HitLineFinder([sniff]).Find(Entry);
    }

    private static SniffEvent Hit(long time, uint spell = Whip) => new() { TimeMs = time, Type = SniffEventType.SpellCast, Guid = "player", Spell = spell, Targets = ["a"] };

    private static SniffEvent Line(long time, string text = "Me make you eat whip!") => new() { Packet = (int)time, TimeMs = time, Type = SniffEventType.Chat, Guid = "a", Entry = Entry, ObjectType = UniversalHighGuid.Creature, Text = text };

    [TestCase(150, 3, true)]
    [TestCase(1500, 3, false, Description = "not at once")]
    [TestCase(150, 40, false, Description = "it is hit all the time")]
    public void ASpellMakesItSpeak(int delay, int hits, bool isFound)
    {
        var found = Find(Enumerable.Range(0, hits).Select(i => Hit(i * Minute)), Enumerable.Range(0, 3).Select(i => Line(i * Minute + delay, i == 0 ? "NO!" : "Whip!")));
        Assert.That(found?.To, Is.EqualTo(isFound ? Whip : null));
        if (found != null)
            Assert.That((found.Count, found.Hits, found.Line.Lines.Count()), Is.EqualTo((3, 3, 2)));
    }

    [TestCase(5, 3000, 5, true)]
    [TestCase(4, 3000, 4, false, Description = "too few lines")]
    [TestCase(5, 3000, 9, false, Description = "often it says nothing")]
    [TestCase(5, 9000, 5, false, Description = "much later")]
    public void ItCanSpeakLater(int lines, int delay, int hits, bool isFound)
    {
        var found = Find(Enumerable.Range(0, hits).Select(i => Hit(i * Minute)), Enumerable.Range(0, lines).Select(i => Line(i * Minute + delay + i * 200, $"{i % 3}")));
        Assert.That(found?.After, Is.EqualTo(isFound ? new TimeRange(delay, delay + (lines - 1) * 200) : null));
    }

    [Test]
    public void LinesAfterDifferentTimesAreNoAnswers() =>
        Assert.That(Find(Enumerable.Range(0, 5).Select(i => Hit(i * Minute)), Enumerable.Range(0, 5).Select(i => Line(i * Minute + 1000 + i * 1000))), Is.Null);

    [TestCase(SniffEventType.CombatEnter)]
    [TestCase(SniffEventType.Death)]
    public void TheLinesOfTheFightAreNoAnswers(SniffEventType type) =>
        Assert.That(Find([Hit(0), Hit(Minute), Hit(2 * Minute)], Enumerable.Range(0, 3).SelectMany(i => new[] { Line(i * Minute + 100), Event(type, i * Minute + 200) })), Is.Null);

    [TestCase(6, 0, true)]
    [TestCase(1, 0, false, Description = "it can speak in every fight")]
    [TestCase(6, 6, false, Description = "the player only opens the fights with it")]
    public void ASpellMakesItAttackAndSpeak(int silentFights, int silentHits, bool isFound)
    {
        var found = Find([.. Enumerable.Range(0, 3 + silentHits).Select(i => Hit(i * Minute))], [.. Enumerable.Range(0, 3 + silentFights).Select(i => Event(SniffEventType.CombatEnter, i * Minute + 50)),
            .. Enumerable.Range(0, 3).Select(i => Line(i * Minute + 200))]);
        Assert.That((found?.To, found?.StartsFight ?? false), Is.EqualTo((isFound ? Whip : (uint?)null, isFound)));
    }

    [Test]
    public void TheSpellWhichComesWithoutLinesTooIsNotTheReason()
    {
        const uint each = 78315;
        var found = Find(Enumerable.Range(0, 3).SelectMany(i => new[] { Hit(i * Minute), Hit(i * Minute, each), Hit(i * Minute + 5000, each) }), Enumerable.Range(0, 3).Select(i => Line(i * Minute + 100)));
        Assert.That((found?.To, found?.Hits), Is.EqualTo((Whip, 3)));
        Assert.That(found!.AllBefore, Is.EqualTo(new[] { each, Whip }));
    }
}
