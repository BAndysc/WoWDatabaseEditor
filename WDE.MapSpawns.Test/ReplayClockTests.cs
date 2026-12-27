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
