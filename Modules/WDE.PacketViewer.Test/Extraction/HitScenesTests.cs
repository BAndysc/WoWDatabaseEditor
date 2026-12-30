using System;
using System.Collections.Generic;
using System.Linq;
using NSubstitute;
using NUnit.Framework;
using WDE.Common.Services;
using WDE.PacketViewer.Extraction.Combat;
using WDE.PacketViewer.Extraction.Drafts;
using WDE.PacketViewer.Extraction.Extractors;
using WDE.PacketViewer.Extraction.Movement;
using WDE.PacketViewer.Mcp.SniffEvents;
using WowPacketParser.Proto;

namespace WDE.PacketViewer.Test.Extraction;

/// <summary>Lazy workers: the spell of an item wakes them, they work at a pile, go home and sleep until they are woken, or until the aura ends.</summary>
public class HitScenesTests
{
    private const uint Worker = 10556, Pile = 175784, Awaken = 19938, Sleep = 17743;
    private const int Minute = 60_000, SleepMs = 2 * Minute;

    private static UniversalGuid ObjectOf(uint entry, int number) => new() { Entry = entry, KindCase = UniversalGuid.KindOneofCase.Guid64, Guid64 = new UniversalGuid64 { Low = (ulong)number + 1 } };

    private static string GuidOf(int worker) => $"worker{worker}";

    /// <param name="wakes">by the player, otherwise the aura ends</param>
    /// <param name="isMarkedRandom">as the movement looks at first</param>
    /// <param name="getsOutOfSight">before it is back at home</param>
    private static SniffEventCollector Sniff(Func<int, bool> wakes, bool isMarkedRandom = false, bool getsOutOfSight = false)
    {
        var sniff = SceneDoubtsTests.NewSniff();
        const int workers = 4;
        for (int i = 0; i < workers; ++i)
        {
            var (guid, x) = (GuidOf(i), i * 100f);
            sniff.Objects[ObjectOf(Worker, i)] = new SniffObjectInfo { Guid = guid, Entry = Worker, ObjectType = UniversalHighGuid.Creature, Map = 1, FirstPosition = [x, 0, 0] };
            sniff.Objects[ObjectOf(Pile, i)] =
                new SniffObjectInfo { Guid = $"pile{i}", Entry = Pile, ObjectType = UniversalHighGuid.GameObject, Map = 1, FirstPosition = [x + 20, 0, 0] };
            var move = isMarkedRandom ? SniffEventType.MoveRandom : SniffEventType.Move;
            for (int j = 0; j < (isMarkedRandom ? 2 : 0); ++j)
                sniff.Objects.Values.First(o => o.Guid == guid).EventCounts.Increase(SniffEventType.MoveRandom);
            var start = (i + 1) * 5 * Minute;
            Add(start - 10_000, SniffEventType.AuraApplied, e => e.Spell = Sleep);
            if (wakes(i))
                Add(start, SniffEventType.SpellCast, e => (e.Spell, e.Targets, e.Guid, e.Entry, e.ObjectType) = (Awaken, [guid], "player", null, UniversalHighGuid.Player));
            Add(start + 1, SniffEventType.AuraRemoved, e => e.Spell = Sleep);
            if (wakes(i))
                Add(start + 100, SniffEventType.Chat, e => e.Text = "Back to work!");
            Add(start + 200, move, e => (e.Position, e.DurationMs) = ([x + 19, 0, 0], 5000));
            Add(start + 6000, SniffEventType.Emote, e => e.Id = 16);
            if (getsOutOfSight)
                Add(start + 7000, SniffEventType.OutOfRange);
            Add(start + 8000, move, e => (e.Position, e.DurationMs) = ([x, 0, 0], 5000));
            Add(start + 13_100, SniffEventType.SpellCast, e => (e.Spell, e.Target) = (Sleep, guid));

            void Add(long time, SniffEventType type, Action<SniffEvent>? with = null)
            {
                var e = new SniffEvent { Packet = (int)time, TimeMs = time, Type = type, Guid = guid, Entry = Worker, ObjectType = UniversalHighGuid.Creature };
                with?.Invoke(e);
                sniff.Events.Add(e);
            }
        }
        return sniff;
    }

    private static HitScene? Find(SniffEventCollector sniff) => new HitScenes([sniff], new HitLineFinder([sniff])).Of(Worker);

    private static IDbcSpellService Spells
    {
        get
        {
            var spells = Substitute.For<IDbcSpellService>();
            spells.Exists(Sleep).Returns(true);
            spells.GetSpellDuration(Sleep).Returns(TimeSpan.FromMilliseconds(SleepMs));
            return spells;
        }
    }

    [Test]
    public void TheHitStartsAllOfItUpToTheSleep()
    {
        var scene = Find(Sniff(_ => true))!;
        Assert.That(scene.Lines.To, Is.EqualTo(Awaken));
        Assert.That(scene.Things.Single().Target.Entry, Is.EqualTo(Pile));
        Assert.That(scene.Plays, Has.Count.EqualTo(4));
        var first = scene.Plays.MinBy(p => p.FromPacket);
        Assert.That(first, Is.EqualTo(new HitPlay(0, GuidOf(0), 5 * Minute, 5 * Minute + 13_100, 13_100, true)));
    }

    [Test]
    public void WhoGetsOutOfSightIsNoWholePlay()
    {
        var scene = Find(Sniff(_ => true, getsOutOfSight: true))!;
        Assert.That(scene.Plays.Select(p => (p.IsWhole, p.DurationMs)).Distinct(), Is.EqualTo(new[] { (false, 6000L) }));
    }

    /// <summary>E.g. a pile which stands farther away than the usual ones: the creature goes there again and again, but that is no way home.</summary>
    [Test]
    public void WhoHasNotWorkedYetIsNotBack()
    {
        var sniff = Sniff(_ => true);
        foreach (var time in new[] { 1, 5 * Minute + 150 })
            sniff.Events.Insert(sniff.Events.FindIndex(e => e.TimeMs > time), new SniffEvent
            {
                Packet = time, TimeMs = time, Type = SniffEventType.Move, Guid = GuidOf(0), Entry = Worker, ObjectType = UniversalHighGuid.Creature, Position = [0, 30, 0], DurationMs = 10
            });
        Assert.That(Find(sniff)!.Plays.Select(p => p.DurationMs), Is.All.EqualTo(13_100));
    }

    [Test]
    public void MovesToThingsAreNotRandom()
    {
        var sniff = Sniff(_ => true, isMarkedRandom: true);
        sniff.FinishMoves();
        Assert.That(sniff.Events.Count(e => e.Type == SniffEventType.MoveRandom), Is.Zero);
        Assert.That(sniff.Objects.Values.First(o => o.Guid == GuidOf(0)).EventCounts, Is.EquivalentTo(new Dictionary<SniffEventType, int> { [SniffEventType.Move] = 2 }));
        Assert.That(Find(sniff), Is.Not.Null);
    }

    [Test]
    public void TheEndOfTheAuraStartsTheWorkAgain()
    {
        var rest = SceneRest.Find(Sniff(i => i == 0), Worker, Sleep, Spells);
        Assert.That(rest, Is.EqualTo(new SceneRest(Sleep, SleepMs, 199, 3)));
        Assert.That(rest!.PauseMs, Is.EqualTo(SleepMs));
        Assert.That(SceneRest.Find(Sniff(_ => true), Worker, Sleep, Spells), Is.Null, "the player woke all of them");
    }

    [Test]
    public void TheWayBackIsToTheOwnPlace()
    {
        var sniff = Sniff(_ => true);
        var steps = SceneBuilder.Build(sniff, [GuidOf(0)], sniff.ObjectsByGuid(), 5 * Minute, 6 * Minute, Spells, GuidOf(0));
        Assert.That(steps.Where(s => s.Kind == SceneStepKind.Move).Select(s => (s.Goal?.Target.Entry, s.ToHome)), Is.EqualTo(new[] { ((uint?)Pile, false), (null, true) }));
    }
}
