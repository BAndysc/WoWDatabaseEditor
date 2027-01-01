using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using WDE.PacketViewer.Extraction;
using WDE.PacketViewer.Extraction.Verification;

namespace WDE.PacketViewer.Test.Extraction;

public class TalkPartnersTests
{
    private static long[] Times(int count, long every, long from = 0) => [.. Enumerable.Range(0, count).Select(i => from + i * every)];

    [Test]
    public void WhoTakesTurnsTalks() => Assert.That(TalkPartners.MeetingsWhenIndependent(Times(20, 6000), Times(20, 6000, 3000)), Is.GreaterThan(4));

    [Test]
    public void TheyCanNodTogether() => Assert.That(TalkPartners.MeetingsWhenIndependent(Times(20, 6000), [.. Times(20, 6000, 3000).Concat([12001]).Order()]), Is.GreaterThan(4));

    [Test]
    public void TwoTimersMeetByChance() => Assert.That(TalkPartners.MeetingsWhenIndependent(Times(20, 6000), Times(20, 5300, 100)), Is.Null);

    [Test]
    public void AFewGesturesProveNothing() => Assert.That(TalkPartners.MeetingsWhenIndependent(Times(3, 60000), Times(3, 60000, 30000)), Is.LessThan(1));

    [TestCase(new long[] { 5950, 26606, 5950 + 200_000, 26606 + 200_000 }, true, Description = "6 s after each line")]
    [TestCase(new long[] { 5950, 29000, 5950 + 200_000, 33000 + 200_000 }, false, Description = "only two of them fit")]
    [TestCase(new long[] { 5950, 26606 }, false, Description = "that is chance")]
    public void WhoAnswersHasNoTimer(long[] gestures, bool isAnswer) =>
        Assert.That(TalkPartners.AreAnswers(gestures, [0, 14500, 20656, 200_000, 214_500, 220_656]), Is.EqualTo(isAnswer));

    [Test]
    public void WhoWasOutOfSightForLongDoesNotGestureSeldom()
    {
        long[] gestures = [4000, 10000, 18000, 24000, 31000, 37000], deeds = [0, 6000, 14000, 20000, 29000, 34000];
        Assert.That(TalkPartners.AreAnswers([.. gestures, .. gestures.Select(g => g * 11 / 10 + 5_000_000)], [.. deeds, .. deeds.Select(d => d + 5_000_000)]), Is.False);
    }

    [Test]
    public void TwoEqualTimersKeepTheirDistance() => Assert.That(TalkPartners.AreAnswers(Times(20, 60000, 3000), Times(20, 60000)), Is.False);

    [TestCase(7700, true)]
    [TestCase(5200, false, Description = "each has its own reason to begin")]
    public void WhoBeginsEachRoundAfterTheOtherAnswers(long lastDelay, bool isAnswer)
    {
        long[] rounds = [0, 123_700, 268_200], delays = [7700, 7650, lastDelay];
        Assert.That(TalkPartners.AreAnswers([.. rounds.Zip(delays, (start, delay) => Times(5, 9700, start + delay)).SelectMany(t => t)], [.. rounds.SelectMany(start => Times(5, 9700, start))]), Is.EqualTo(isAnswer));
    }

    [Test]
    public void TimersWhichWereSeenAFewTimesAreNoRounds()
    {
        long[] rounds = [0, 97_000, 970_000];
        Assert.That(TalkPartners.AreAnswers([.. rounds.SelectMany(start => Times(5, 9700, start + 7700))], [.. rounds.SelectMany(start => Times(5, 9700, start))]), Is.False);
    }

    [Test]
    public void OnlyTheTimeInWhichBothWereSeenCounts() => Assert.That(TalkPartners.MeetingsWhenIndependent(Times(20, 6000), Times(20, 6000, 500_000)), Is.Null);

    [Test]
    public void BothHaveOneTimer()
    {
        List<long> gestures = [0];
        for (int i = 0; i < 30; ++i)
            gestures.Add(gestures[^1] + 3600 + i % 3 * 1200);
        Assert.That(TalkPartners.ClockOf([.. gestures, gestures[^1] + 60_000]), Is.EqualTo(new TimeRange(3600, 6000)));
        Assert.That(TalkPartners.ClockOf([.. Times(20, 6000), .. Times(20, 7300, 1000)]), Is.Null);
    }
}
