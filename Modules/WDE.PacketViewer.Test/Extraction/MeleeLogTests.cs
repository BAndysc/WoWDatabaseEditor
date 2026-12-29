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

    [TestCase("tank", 1500, true)]
    [TestCase("mage", 1500, false)]
    [TestCase("mage", 30000, false, Description = "too far from both blows")]
    public void WhoIsHitBeforeAndAfterIsNextToIt(string victim, long time, bool isNext) => Assert.That(log.IsNextTo("boss", victim, time), Is.EqualTo(isNext));

    [Test]
    public void WhoDiesRightAfterTheCastDidNotTurnBack()
    {
        log.AddTarget("boss", "tank", 0);
        log.AddTarget("boss", "mage", 10000);
        log.AddTarget("boss", null, 11200);
        Assert.That(log.TurnsTo("boss", "mage", 10000), Is.True);
    }

    [TestCase(5000, true, TestName = "It attacks the target of its spell from then on")]
    [TestCase(1000, false, TestName = "It looked at the target only for the cast")]
    [TestCase(null, true, TestName = "Until the end")]
    public void TheTargetOfASpellCanBeTheNewVictim(int? turnsBackAfter, bool isNewVictim)
    {
        log.AddTarget("boss", "tank", 0);
        log.AddTarget("boss", "mage", 10010);
        if (turnsBackAfter is { } after)
            log.AddTarget("boss", "tank", 10000 + after);
        Assert.That(log.TurnsTo("boss", "mage", 10000), Is.EqualTo(isNewVictim));
        Assert.That(log.TurnsTo("boss", "tank", 10000), Is.False);
        Assert.That(log.TurnsTo("boss", "mage", 20000), Is.False);
    }

    [TestCase(1000, true)]
    [TestCase(60000, false)]
    public void TheOnesWhoHitItAreEnemiesToo(long time, bool several) => Assert.That(log.HasSeveralEnemies("boss", time), Is.EqualTo(several));

    [TestCase("boss", "healer", true)]
    [TestCase("boss", "king", false)]
    [TestCase("nobody", "king", false)]
    public void OneBlowIsAFight(string unit, string one, bool hasFought) => Assert.That(log.HasFoughtWith(unit, one), Is.EqualTo(hasFought));
}
