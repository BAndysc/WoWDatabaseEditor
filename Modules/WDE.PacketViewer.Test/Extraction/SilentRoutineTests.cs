using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using WDE.PacketViewer.Extraction.Combat;
using WDE.PacketViewer.Extraction.Drafts;
using WDE.PacketViewer.Extraction.Movement;
using WDE.PacketViewer.Mcp.SniffEvents;

namespace WDE.PacketViewer.Test.Extraction;

public class SilentRoutineTests
{
    private const uint Cast = 48758, Catch = 48752;
    private const int Eat = 7, Fishing = 379;
    private const string Bear = "bear";

    private readonly List<SniffEvent> events = [];

    [SetUp]
    public void Clear() => events.Clear();

    private void Add(long time, SniffEventType type, uint? spell = null, int? emote = null, uint? id = null) =>
        events.Add(new SniffEvent { Packet = events.Count + 1, TimeMs = time, Type = type, Guid = Bear, Spell = spell, Emote = emote, Id = id });

    /// <summary>It fishes at a time.</summary>
    /// <param name="start">in ms</param>
    /// <param name="hasCatch">it eats something then</param>
    /// <param name="late">so much later than usual comes the catch</param>
    private void Fish(long start, bool hasCatch = true, int late = 0)
    {
        Add(start, SniffEventType.SpellCast, Cast);
        Add(start, SniffEventType.EmoteState, id: Fishing);
        if (!hasCatch)
            return;
        Add(start + 13_000 + late, SniffEventType.SpellCast, Catch);
        Add(start + 13_400 + late, SniffEventType.Emote, emote: Eat);
        Add(start + 18_000 + late, SniffEventType.EmoteState, id: 0);
        Add(start + 19_000 + late, SniffEventType.Move);
    }

    private SilentRoutine? Find() => SilentRoutine.Find([new DeedsOfUnit(0, Bear, events)]);

    [Test]
    public void TheSameThingsInTheSameOrderAreARoutine()
    {
        for (int i = 0; i < 4; ++i)
            Fish(i * 90_000 + i * i * 7000);
        var routine = Find()!;
        Assert.That(routine.First, Is.EqualTo(new StepKind(SceneStepKind.Cast, Cast)));
        Assert.That(routine.Steps.Select(s => s.Step), Is.EqualTo(new StepKind[] { new(SceneStepKind.EmoteState, Fishing), new(SceneStepKind.Cast, Catch), new(SceneStepKind.Emote, Eat), new(SceneStepKind.EmoteState, 0) }));
        Assert.That((routine.Plays.Count, routine.Plays[0].FromPacket, routine.Plays[0].ToPacket), Is.EqualTo((4, 1, 6)), "with the way on");
    }

    private static readonly float[] Home = [0, 0, 0], Butt = [3, 0, 0];

    /// <summary>It goes to a place, shoots there and comes back: a timer sends it when its stays at home differ, and a path when they don't.</summary>
    [TestCase(20_000, true)]
    [TestCase(0, false)]
    public void AnErrandIsARoutineWhenItsPausesDiffer(int more, bool isRoutine)
    {
        for (int i = 0; i < 4; ++i)
        {
            var start = 10_000 + i * 100_000 + i * i * more;
            events.Add(new SniffEvent { Packet = events.Count + 1, TimeMs = start, Type = SniffEventType.Move, Guid = Bear, Position = Butt, DurationMs = 1200 });
            Add(start + 5000, SniffEventType.SpellCast, Cast);
            events.Add(new SniffEvent { Packet = events.Count + 1, TimeMs = start + 6000, Type = SniffEventType.Move, Guid = Bear, Position = Home, DurationMs = 1200 });
            Add(start + 7200, SniffEventType.Turn);
        }
        var routine = SilentRoutine.Find([new DeedsOfUnit(0, Bear, events) { Trips = HomeTrips.Of(events) }]);
        if (!isRoutine)
        {
            Assert.That(routine, Is.Null);
            return;
        }
        Assert.That(routine!.First, Is.EqualTo(new StepKind(SceneStepKind.Move, 1)));
        Assert.That(routine.Steps.Select(s => s.Step), Is.EqualTo(new StepKind[] { new(SceneStepKind.Cast, Cast), new(SceneStepKind.Move, HomeTrips.Home) }));
        Assert.That((routine.Plays.Count, routine.Plays[0].FromPacket, routine.Plays[0].ToPacket), Is.EqualTo((4, 1, 4)), "with the turn at home");
    }

    /// <param name="ways">the x of the places, 0 = home</param>
    /// <param name="isErrand">no path does that</param>
    [TestCase("5 0 10 0 15 0 5 0", true)]
    [TestCase("5 0 10 0 5 0", false, Description = "a path between two ends")]
    [TestCase("5 10 0 15 0 5 0", false, Description = "it goes on without coming home")]
    public void SeveralPlacesWithTheHomeInBetweenAreErrands(string ways, bool isErrand)
    {
        var (time, from) = (0, 0f);
        foreach (var x in ways.Split(' ').Select(float.Parse))
        {
            events.Add(new SniffEvent { Packet = events.Count + 1, TimeMs = time, Type = SniffEventType.Move, Guid = Bear, From = [from, 0, 0], Position = [x, 0, 0], DurationMs = 1000 });
            from = x;
            time += x == 0 ? 50_000 + time / 2 : 8000;
        }
        Add(time, SniffEventType.Turn);
        Assert.That(HomeTrips.Of(events)!.DescribeErrands(), isErrand ? Does.Contain("3 places") : Is.Null);
    }

    [Test]
    public void AWayWhichEndsOutOfSightLeadsNowhere()
    {
        SniffEvent Way(long time, float x) => new() { Packet = events.Count + 1, TimeMs = time, Type = SniffEventType.Move, Guid = Bear, Position = [x, 0, 0], DurationMs = 5000 };
        events.Add(Way(0, 5));
        events.Add(Way(10_000, 0));
        events.Add(Way(50_000, 10));
        Add(52_000, SniffEventType.OutOfRange);
        Assert.That(HomeTrips.Of(events)!.Places.Keys, Is.EqualTo(new[] { 1, 2 }));
    }

    [Test]
    public void ACatchDoesNotComeEachTime()
    {
        for (int i = 0; i < 8; ++i)
            Fish(i * 90_000, i % 2 == 0);
        var routine = Find()!;
        Assert.That(routine.Steps.Where(s => s.IsRare(routine)).Select(s => s.Step.Id), Is.EqualTo(new uint[] { Catch, Eat, 0 }));
    }

    [Test]
    public void OtherPausesEachTimeAreTimers()
    {
        for (int i = 0; i < 5; ++i)
            Fish(i * 90_000, late: i * 4000);
        Assert.That(Find()?.Steps.Any(s => s.Step.Id == Catch), Is.Not.True);
    }

    /// <summary>Only who is close hears the line at the end, the others see its emote. Once it went out of sight before.</summary>
    [TestCase(false, 2)]
    [TestCase(true, 0, Description = "each time at another time")]
    public void TheEndBelongsToItWhenItWasSeenTwice(bool isRandom, int more)
    {
        const int question = 6, point = 25, laugh = 11, nod = 273;
        for (int i = 0; i < 3; ++i)
        {
            var start = i * 100_000;
            Add(start, SniffEventType.Emote, emote: question);
            Add(start + 5000, SniffEventType.Emote, emote: point);
            Add(start + 10_000, SniffEventType.Emote, emote: laugh);
            if (i == 1)
            {
                Add(start + 11_000, SniffEventType.OutOfRange);
                continue;
            }
            Add(start + 15_000 + (isRandom ? i * 2000 : 0), i == 0 ? SniffEventType.Emote : SniffEventType.Chat, emote: 1);
            Add(start + 18_000, SniffEventType.Emote, emote: nod);
        }
        var routine = Find()!;
        Assert.That((routine.Steps.Count, routine.Plays[0].More), Is.EqualTo((2, more)));
        Assert.That(routine.Plays[0].ToPacket, Is.EqualTo(more == 0 ? 3 : events.Count), "the play with the line is the best one");
    }

    [Test]
    public void TwoTimesProveNothing()
    {
        Fish(0);
        Fish(90_000);
        Assert.That(Find(), Is.Null);
    }

    [Test]
    public void ATimerWithAnAnswerIsNoScene()
    {
        for (int i = 0; i < 6; ++i)
        {
            Add(i * 30_000, SniffEventType.SpellCast, Cast);
            Add(i * 30_000 + 2000, SniffEventType.Emote, emote: Eat);
        }
        Assert.That(Find(), Is.Null);
    }
}
