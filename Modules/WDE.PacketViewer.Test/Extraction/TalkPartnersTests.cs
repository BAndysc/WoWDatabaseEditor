using System.Linq;
using NUnit.Framework;
using WDE.PacketViewer.Extraction;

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
    public void TwoEqualTimersKeepTheirDistance() => Assert.That(TalkPartners.AreAnswers(Times(20, 60000, 3000), Times(20, 60000)), Is.False);

    [Test]
    public void OnlyTheTimeInWhichBothWereSeenCounts() => Assert.That(TalkPartners.MeetingsWhenIndependent(Times(20, 6000), Times(20, 6000, 500_000)), Is.Null);
}
