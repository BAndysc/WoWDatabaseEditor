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

    private static HitLines? Find(IEnumerable<SniffEvent> hits, IEnumerable<SniffEvent> events) => FinderOf(hits, events).Find(Entry);

    private static HitLineFinder FinderOf(IEnumerable<SniffEvent> hits, IEnumerable<SniffEvent> events, params (string Guid, uint Entry)[] objects)
    {
        var sniff = new SniffEventCollector(Substitute.For<IWaypointProcessor>(), Substitute.For<IChatEmoteSoundProcessor>(), Substitute.For<IRandomMovementDetector>(),
            Substitute.For<IDespawnDetector>(), Substitute.For<ISpellCastProcessor>(), Substitute.For<IAuraSlotTracker>(), Substitute.For<IUpdateObjectFollower>(),
            Substitute.For<IPlayerGuidFollower>(), Substitute.For<IUnitPositionFollower>(), Substitute.For<IMapAreaStore>());
        foreach (var (guid, entry) in objects)
            sniff.Objects[new UniversalGuid { Entry = entry }] = new SniffObjectInfo { Guid = guid, Entry = entry, ObjectType = UniversalHighGuid.Creature };
        sniff.Events.AddRange(hits.Concat(events).OrderBy(e => e.TimeMs));
        return new HitLineFinder([sniff]);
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

    [TestCase(0, true)]
    [TestCase(3, false, Description = "often nobody answers")]
    public void EachOneOfAGroupAnswersTheSpellOfTheLeader(int silentHits, bool isFound)
    {
        const uint call = 88388, sniper = 47614;
        SniffEvent Call(long time, string on) => new() { Packet = (int)time, TimeMs = time, Type = SniffEventType.SpellCast, Guid = "leader", Entry = 47611, ObjectType = UniversalHighGuid.Creature, Spell = call, Targets = [on] };
        SniffEvent OfSniper(long time) => new() { Packet = (int)time, TimeMs = time, Type = SniffEventType.Chat, Guid = "b", Entry = sniper, ObjectType = UniversalHighGuid.Creature, Text = "12 o'clock." };
        SniffEvent[] events =
        [
            Call(0, "a"), Line(200, "Hostile ahead."), Event(SniffEventType.CombatEnter, 300), Call(Minute, "b"), OfSniper(Minute + 200),
            Call(2 * Minute, "a"), Line(2 * Minute + 200, "Enemy here."), Line(3 * Minute, "Right away."), .. Enumerable.Range(4, silentHits).Select(i => Call(i * Minute, "a"))
        ];
        var finder = FinderOf([], events, ("a", Entry), ("b", sniper));
        var found = finder.Find(Entry);
        Assert.That(finder.GroupAnswering(call), Is.EqualTo(isFound ? [Entry, sniper] : System.Array.Empty<uint>()));
        Assert.That((found?.To, found?.Count ?? 0, found?.IsSure ?? false), Is.EqualTo((isFound ? call : (uint?)null, isFound ? 2 : 0, isFound)));
    }

    [Test]
    public void TheSpellWhichComesWithoutLinesTooIsNotTheReason()
    {
        const uint each = 78315;
        var found = Find(Enumerable.Range(0, 3).SelectMany(i => new[] { Hit(i * Minute), Hit(i * Minute, each), Hit(i * Minute + 5000, each) }), Enumerable.Range(0, 3).Select(i => Line(i * Minute + 100)));
        Assert.That((found?.To, found?.Hits), Is.EqualTo((Whip, 3)));
        Assert.That(found!.AllBefore, Is.EqualTo(new[] { each, Whip }));
    }

    private const uint Tamed = 78327, Kobold = 42024;

    [TestCase(3, 3, SniffEventType.Emote, true)]
    [TestCase(2, 2, SniffEventType.Emote, false, Description = "too few")]
    [TestCase(3, 6, SniffEventType.Emote, false, Description = "the other hits did not end it")]
    [TestCase(3, 3, SniffEventType.Death, false, Description = "its corpse goes away")]
    public void ASpellEndsIt(int ends, int hits, SniffEventType before, bool isFound)
    {
        var found = FinderOf(Enumerable.Range(0, hits).Select(i => Hit(i * Minute, Tamed)), Enumerable.Range(0, ends).SelectMany(i => new[]
        {
            Event(before, i * Minute + 100), Event(SniffEventType.Despawn, i * Minute + 250 + i), Event(SniffEventType.Spawn, i * Minute + 30000)
        })).FindEnds(Entry);
        Assert.That(found.Select(e => (e.Hit, e.Count, e.After, e.Credit)), Is.EqualTo(isFound ? new[] { (Tamed, 3, new TimeRange(250, 252), (uint?)null) } : []));
    }

    [Test]
    public void ASpellWhichEndsOthersNeedsFewerHits()
    {
        const uint geomancer = 11917;
        var ends = Enumerable.Range(0, 3).Select(i => (Hit(i * Minute, Tamed), Event(SniffEventType.Despawn, i * Minute + 250)))
            .Concat(Enumerable.Range(5, 2).Select(i => (Hit(i * Minute, Tamed), Event(SniffEventType.Despawn, i * Minute + 250)))).ToList();
        foreach (var (hit, end) in ends.Skip(3))
            (hit.Targets, end.Guid, end.Entry) = (["b"], "b", geomancer);
        Assert.That(FinderOf(ends.Select(e => e.Item1), ends.Select(e => e.Item2)).FindEnds(geomancer).Single().Count, Is.EqualTo(2));
        Assert.That(FinderOf(ends.Skip(3).Select(e => e.Item1), ends.Skip(3).Select(e => e.Item2)).FindEnds(geomancer), Is.Empty);
    }

    [TestCase(3, true)]
    [TestCase(1, false, Description = "it came by chance")]
    public void TheCreditComesWithTheHit(int credits, bool isFound)
    {
        var ends = Enumerable.Range(0, 3).Select(i => Event(SniffEventType.Despawn, i * Minute + 250));
        var given = Enumerable.Range(0, credits).Select(i => new SniffEvent { TimeMs = i * Minute + 20, Type = SniffEventType.QuestKillCredit, Id = Kobold });
        Assert.That(FinderOf(Enumerable.Range(0, 3).Select(i => Hit(i * Minute, Tamed)), ends.Concat(given)).FindEnds(Entry).Single().Credit, Is.EqualTo(isFound ? Kobold : (uint?)null));
    }

    [TestCase(true, false)]
    [TestCase(false, true)]
    public void TheEndOfALaterHitIsNoEndOfTheLine(bool hasLaterHit, bool isOfLine)
    {
        // (each time another one of the entry)
        SniffEvent Of(int i, SniffEvent e)
        {
            e.Targets = e.Targets == null ? null : [$"{i}"];
            e.Guid = e.Targets == null ? $"{i}" : e.Guid;
            return e;
        }
        var hits = Enumerable.Range(0, 3).SelectMany(i => new[] { Of(i, Hit(i * Minute)), Of(i, Hit(i * Minute + (hasLaterHit ? 2000 : -5000), Tamed)) });
        var events = Enumerable.Range(0, 3).SelectMany(i => new[] { Of(i, Line(i * Minute + 100)), Of(i, Event(SniffEventType.Despawn, i * Minute + 2250)) });
        Assert.That(Find(hits, events)?.Then?.Gone != null, Is.EqualTo(isOfLine));
    }
}
