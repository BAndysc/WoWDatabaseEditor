using System;
using System.Collections.Generic;
using NUnit.Framework;
using WDE.SniffRenderer.Rendering;
using WowPacketParser.Proto;

namespace WDE.MapSpawns.Test;

public class ReplayClockTests
{
    private const long End = 60000;

    private static ReplayClock PlayingClock(float speed = 1, long begin = 0, long end = End)
    {
        var clock = ReplayClock.Create(begin, end);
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
            clock.Advance(1.5f);
        Assert.AreEqual(375, clock.Time);
    }

    [Test]
    public void AReplayOfNothingStandsAtItsStart()
    {
        var clock = PlayingClock(end: 0);
        clock.Advance(500);
        Assert.AreEqual(0, clock.Time);
        // a length which makes no sense must not throw: it stopped the whole view
        clock = PlayingClock(end: -1000);
        clock.Advance(500);
        Assert.AreEqual(0, clock.Time);
        clock.Seek(3000);
        Assert.AreEqual(0, clock.Time);
    }

    [Test]
    public void APartOfTheSniffBeginsWhereItDoes()
    {
        var clock = PlayingClock(begin: 20000, end: 30000);
        Assert.AreEqual(20000, clock.Time);
        clock.Seek(0);
        Assert.AreEqual(20000, clock.Time);
        clock.Advance(50000);
        Assert.AreEqual(30000, clock.Time);
    }

    [Test]
    public void StaysInsideTheReplay()
    {
        var clock = PlayingClock(8);
        clock.Advance(100000);
        Assert.AreEqual(End, clock.Time);
        clock.SetSpeed(-8);
        clock.Advance(100000);
        Assert.AreEqual(0, clock.Time);
        clock.Seek(End + 5);
        Assert.AreEqual(End, clock.Time);
    }

    [Test]
    public void PausedClockStands()
    {
        var clock = ReplayClock.Create(0, End);
        clock.Advance(100);
        Assert.AreEqual(0, clock.Time);
    }

    [TestCase(16, true)]
    [TestCase(5000, false)] // too much could happen in the meantime
    public void SteadyOnlyInSmallSteps(float delta, bool steady)
    {
        var clock = PlayingClock();
        clock.Advance(delta);
        clock.BeginUpdate(true);
        Assert.AreEqual(steady, clock.Steady);
    }

    [Test]
    public void NotSteadyBackwardsOrOnAnotherMap()
    {
        var clock = PlayingClock();
        clock.Seek(1000);
        clock.EndUpdate();
        clock.SetSpeed(-1);
        clock.Advance(16);
        clock.BeginUpdate(true);
        Assert.IsFalse(clock.Steady);

        clock = PlayingClock();
        clock.Advance(16);
        clock.BeginUpdate(false);
        Assert.IsFalse(clock.Steady);
    }

    [Test]
    public void SeekIsAJumpUntilItIsShown()
    {
        var clock = PlayingClock();
        clock.Seek(0);
        Assert.IsFalse(clock.Jumped); // it is there already
        clock.Seek(500);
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

public class ReplayCastLookupTests
{
    private static SniffSpellCast Cast(uint spell, long start, long go, long fail = SniffSpellCast.Never, uint castTime = 0) =>
        new() { Spell = spell, StartTime = start, GoTime = go, FailTime = fail, CastTime = castTime };

    private static readonly List<SniffSpellCast> Casts = new()
    {
        Cast(1, 1000, 3000),                              // went off after two seconds
        Cast(2, 5000, SniffSpellCast.Never, fail: 5600),  // was interrupted
        Cast(3, 9000, SniffSpellCast.Never, castTime: 1500) // the sniff has no end of it: the time of the cast counts
    };

    [Test]
    public void TheCastWhichGoesOnIsFound()
    {
        Assert.AreEqual(1u, ReplayStatusSystem.FindCastAt(Casts, 1000)!.Spell);
        Assert.AreEqual(1u, ReplayStatusSystem.FindCastAt(Casts, 2999)!.Spell);
        Assert.AreEqual(2u, ReplayStatusSystem.FindCastAt(Casts, 5300)!.Spell);
        Assert.AreEqual(3u, ReplayStatusSystem.FindCastAt(Casts, 10_400)!.Spell);
    }

    [Test]
    public void NothingBeforeBetweenAndAfterTheCasts()
    {
        Assert.IsNull(ReplayStatusSystem.FindCastAt(Casts, 999));
        Assert.IsNull(ReplayStatusSystem.FindCastAt(Casts, 3000)); // it went off
        Assert.IsNull(ReplayStatusSystem.FindCastAt(Casts, 5600)); // it failed
        Assert.IsNull(ReplayStatusSystem.FindCastAt(Casts, 10_500));
        Assert.IsNull(ReplayStatusSystem.FindCastAt(new List<SniffSpellCast>(), 0));
    }

    private static string HitText(int damage, MeleeVictimState state, bool critical = false)
    {
        Span<char> text = stackalloc char[16];
        var hit = new MeleeHit(1, false, false, critical, damage, state);
        return text[..ReplayStatusSystem.WriteHitText(in hit, text)].ToString();
    }

    [Test]
    public void AHitIsWrittenAsWhatItTookOrWhyItTookNothing()
    {
        Assert.AreEqual("1234", HitText(1234, MeleeVictimState.MeleeVictimHit));
        Assert.AreEqual("77", HitText(77, MeleeVictimState.MeleeVictimBlock), "a part of the hit was blocked");
        Assert.AreEqual("Miss", HitText(0, MeleeVictimState.MeleeVictimIntact));
        Assert.AreEqual("Dodge", HitText(0, MeleeVictimState.MeleeVictimDodge));
        Assert.AreEqual("Parry", HitText(0, MeleeVictimState.MeleeVictimParry));
        Assert.AreEqual("Block", HitText(0, MeleeVictimState.MeleeVictimBlock));
        Assert.AreEqual("0", HitText(0, MeleeVictimState.MeleeVictimHit));
    }

    [Test]
    public void TheTextOfAHitGoesAwayWithTime()
    {
        Assert.AreEqual(1, ReplayStatusSystem.HitOpacity(0));
        Assert.Greater(ReplayStatusSystem.HitOpacity(ReplayStatusSystem.HitTextMs / 2), 0.8f, "readable for most of the time");
        Assert.AreEqual(0, ReplayStatusSystem.HitOpacity(ReplayStatusSystem.HitTextMs));
        Assert.AreEqual(0, ReplayStatusSystem.HitOpacity(ReplayStatusSystem.HitTextMs * 3));
    }

    [Test]
    public void NamesOfCastsDontCoverEachOther()
    {
        // of one moment: apart from the start
        float first = ReplayStatusSystem.GetCastRise(0);
        float second = ReplayStatusSystem.GetCastRiseAbove(first, 0, 0);
        float third = ReplayStatusSystem.GetCastRiseAbove(second, 0, 0);
        Assert.That(second, Is.GreaterThan(first));
        Assert.That(third - second, Is.EqualTo(second - first).Within(0.001f));
        // a later one doesn't make the older one jump
        float before = ReplayStatusSystem.GetCastRise(200);
        Assert.That(ReplayStatusSystem.GetCastRiseAbove(0, 0, 200), Is.EqualTo(before).Within(0.001f));
        // long after that one the older is far enough by itself
        float old = ReplayStatusSystem.GetCastRise(1700);
        Assert.That(ReplayStatusSystem.GetCastRiseAbove(ReplayStatusSystem.GetCastRise(500), 500, 1700), Is.EqualTo(old).Within(0.001f));
    }
}
