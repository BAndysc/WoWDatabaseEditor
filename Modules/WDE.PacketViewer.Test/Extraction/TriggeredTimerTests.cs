using NUnit.Framework;
using WDE.PacketViewer.Extraction.Combat;
using WDE.PacketViewer.Extraction.Verification;

namespace WDE.PacketViewer.Test.Extraction;

public class TriggeredTimerTests
{
    [Test]
    public void RegularCastsAreOfATimer() => Assert.That(TriggeredTimer.Of([8500, 8400, 8600, 17000, 8500, 8700]), Is.EqualTo(new TimeRange(8400, 8700)));

    [TestCase(8500, 8400, 8600, Description = "too few")]
    [TestCase(1000, 1000, 1000, 1000, 1000, 1000, Description = "ticks")]
    [TestCase(4000, 9000, 15000, 30000, 6000, 22000, Description = "ever other pauses")]
    public void OthersAreNot(params int[] pauses) => Assert.That(TriggeredTimer.Of(pauses), Is.Null);
}
