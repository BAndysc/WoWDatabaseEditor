using NUnit.Framework;
using WDE.SniffRenderer.Rendering;

namespace WDE.MapSpawns.Test;

public class ReplayClockTests
{
    private const long End = 60000;

    private static ReplayClock PlayingClock(float speed = 1)
    {
        var clock = ReplayClock.Create();
        clock.SetPlaying(true);
        clock.SetSpeed(speed);
        clock.BeginUpdate(true);
        clock.EndUpdate();
        return clock;
    }

    [Test]
    public void ShortFramesAddUp()
    {
        var clock = PlayingClock(0.25f);
        for (int i = 0; i < 1000; ++i)
            clock.Advance(1.5f, End);
        Assert.AreEqual(375, clock.Time);
    }

    [Test]
    public void StaysInsideTheReplay()
    {
        var clock = PlayingClock(8);
        clock.Advance(100000, End);
        Assert.AreEqual(End, clock.Time);
        clock.SetSpeed(-8);
        clock.Advance(100000, End);
        Assert.AreEqual(0, clock.Time);
        clock.Seek(End + 5, End);
        Assert.AreEqual(End, clock.Time);
    }

    [Test]
    public void PausedClockStands()
    {
        var clock = ReplayClock.Create();
        clock.Advance(100, End);
        Assert.AreEqual(0, clock.Time);
    }

    [TestCase(16, true)]
    [TestCase(5000, false)] // too much could happen in the meantime
    public void SteadyOnlyInSmallSteps(float delta, bool steady)
    {
        var clock = PlayingClock();
        clock.Advance(delta, End);
        clock.BeginUpdate(true);
        Assert.AreEqual(steady, clock.Steady);
    }

    [Test]
    public void NotSteadyBackwardsOrOnAnotherMap()
    {
        var clock = PlayingClock();
        clock.Seek(1000, End);
        clock.EndUpdate();
        clock.SetSpeed(-1);
        clock.Advance(16, End);
        clock.BeginUpdate(true);
        Assert.IsFalse(clock.Steady);

        clock = PlayingClock();
        clock.Advance(16, End);
        clock.BeginUpdate(false);
        Assert.IsFalse(clock.Steady);
    }

    [Test]
    public void SeekIsAJumpUntilItIsShown()
    {
        var clock = PlayingClock();
        clock.Seek(0, End);
        Assert.IsFalse(clock.Jumped); // it is there already
        clock.Seek(500, End);
        Assert.IsTrue(clock.Jumped);
        clock.BeginUpdate(true);
        clock.EndUpdate();
        Assert.IsFalse(clock.Jumped);
        Assert.IsFalse(clock.TimeChanged);
    }

    [Test]
    public void PausingRefreshesTheObjects()
    {
        var clock = PlayingClock();
        clock.SetPlaying(true);
        Assert.IsFalse(clock.Refresh);
        clock.SetPlaying(false);
        Assert.IsTrue(clock.Refresh);
    }
}

public class ReplayDayTimeTests
{
    [Test]
    public void DayTimeGoesOnFromTheLogin()
    {
        var replay = new SniffReplay();
        Assert.IsNull(replay.GetDayTimeAt(1000));
        replay.DayTime.Add(60_000, 21 * 60 + 7); // 21:07 a minute into the sniff
        Assert.AreEqual(21 * 60 + 7, replay.GetDayTimeAt(60_000));
        Assert.AreEqual(21 * 60 + 17, replay.GetDayTimeAt(660_000));
        Assert.AreEqual(21 * 60 + 6, replay.GetDayTimeAt(0)); // before the login the clock runs back
        Assert.AreEqual(7, replay.GetDayTimeAt(60_000 + 3 * 3600_000L)); // over midnight
    }
}

public class ReplayTimelineTests
{
    private static ReplayTimeline Timeline()
    {
        var replay = new SniffReplay();
        replay.PlayerUpdates.Add(10_000, PlayerUpdate.QuestAccepted(5, 26209));
        replay.PlayerUpdates.Add(20_000, PlayerUpdate.UseItem(6, 79262)); // not marked
        replay.PlayerUpdates.Add(50_000, PlayerUpdate.QuestCompleted(9, 26209));
        var speaker = new SniffObject();
        speaker.Chats.Add(30_000, new ChatMessage(7, "Hello", default));
        speaker.Chats.Add(35_000, default); // the text went away
        replay.AllObjects[default] = speaker;
        return new ReplayTimeline(replay);
    }

    [Test]
    public void NextEventIsTheFirstOneAfterTheTime()
    {
        var timeline = Timeline();
        Assert.AreEqual(10_000, timeline.FindNext(0));
        Assert.AreEqual(30_000, timeline.FindNext(10_000));
        Assert.AreEqual(50_000, timeline.FindNext(30_000));
        Assert.IsNull(timeline.FindNext(50_000));
    }

    [Test]
    public void PreviousEventSkipsTheOneWhichHasJustPassed()
    {
        var timeline = Timeline();
        Assert.IsNull(timeline.FindPrevious(10_000));
        Assert.AreEqual(10_000, timeline.FindPrevious(30_500));
        Assert.AreEqual(30_000, timeline.FindPrevious(40_000));
        Assert.AreEqual(50_000, timeline.FindPrevious(60_000));
    }

    [Test]
    public void SniffWithoutEventsHasAnEmptyTimeline()
    {
        Assert.IsTrue(new ReplayTimeline(new SniffReplay()).IsEmpty);
        Assert.IsNull(new ReplayTimeline(new SniffReplay()).FindNext(0));
    }
}
