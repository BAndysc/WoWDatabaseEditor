using NUnit.Framework;
using WDE.PacketViewer.Extraction.Combat;

namespace WDE.PacketViewer.Test.Extraction;

public class MeleeLogTests
{
    private readonly MeleeLog log = new();

    public MeleeLogTests()
    {
        log.Add("boss", "tank", 0);
        log.Add("healer", "boss", 1000);
        log.Add("boss", "tank", 2000);
        log.Add("boss", "mage", 4000);
        log.Add("boss", "mage", 60000);
    }

    [TestCase(1500, "tank")]
    [TestCase(3000, null, TestName = "It changed")]
    [TestCase(30000, null, TestName = "Too long ago")]
    [TestCase(70000, null, TestName = "It is over")]
    public void TheVictimIsTheOneBeforeAndAfter(long time, string? victim) => Assert.That(log.VictimAt("boss", time), Is.EqualTo(victim));

    [TestCase(1000, true)]
    [TestCase(60000, false)]
    public void TheOnesWhoHitItAreEnemiesToo(long time, bool several) => Assert.That(log.HasSeveralEnemies("boss", time), Is.EqualTo(several));

    [TestCase("boss", "healer", true)]
    [TestCase("boss", "king", false)]
    [TestCase("nobody", "king", false)]
    public void OneBlowIsAFight(string unit, string one, bool hasFought) => Assert.That(log.HasFoughtWith(unit, one), Is.EqualTo(hasFought));
}
