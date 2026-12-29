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

    [Test]
    public void OnlyTheTimeInWhichBothWereSeenCounts() => Assert.That(TalkPartners.MeetingsWhenIndependent(Times(20, 6000), Times(20, 6000, 500_000)), Is.Null);
}
