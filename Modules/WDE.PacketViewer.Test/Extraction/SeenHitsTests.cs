using System.Collections.Generic;
using System.Linq;
using NSubstitute;
using NUnit.Framework;
using WDE.Common.Services;
using WDE.PacketViewer.Extraction;
using WDE.PacketViewer.Mcp.SniffEvents;

namespace WDE.PacketViewer.Test.Extraction;

public class SeenHitsTests
{
    private const uint Fire = 84789, Spread = 84788;
    private const int Minute = 60_000;

    private static SniffEvent Hit(long time, uint spell, string caster = "enemy") =>
        new() { Packet = (int)time, TimeMs = time, Type = SniffEventType.SpellCast, Guid = caster, Spell = spell, Targets = ["a"] };

    private static HitCause? CauseOf(IEnumerable<SniffEvent> hits, params long[] deeds) => new SeenHits([[.. hits]]).CauseOf([new SeenHits.Deeds(0, "a", deeds)]);

    [TestCase(300, true)]
    [TestCase(5000, false, Description = "too long after the hit")]
    public void MostCastsComeAfterAHit(int delay, bool isCause)
    {
        long[] hits = [.. Enumerable.Range(1, 6).Select(i => (long)i * Minute)];
        var cause = CauseOf(hits.Select((time, i) => Hit(time, i % 2 == 0 ? Fire : Spread)), [.. hits.Select(h => h + delay)]);
        Assert.That(cause?.Spells, isCause ? Is.EquivalentTo(new[] { Fire, Spread }) : Is.Null);
    }

    [Test]
    public void WhoIsHitAllTheTimeHasATimer() =>
        Assert.That(CauseOf(Enumerable.Range(0, 300).Select(i => Hit(i * 1000, Fire)), 10_100, 60_100, 110_100, 160_100, 210_100, 260_100), Is.Null);

    [Test]
    public void ItsOwnCastIsNoHit() => Assert.That(CauseOf(Enumerable.Range(1, 6).Select(i => Hit(i * Minute, Fire, "a")), [.. Enumerable.Range(1, 6).Select(i => (long)i * Minute + 100)]), Is.Null);

    [TestCase(200, Fire)]
    [TestCase(1000, null)]
    public void EveryLineComesAtOnceAfterTheHit(int delay, uint? spell)
    {
        var hits = new SeenHits([[Hit(Minute, Fire), Hit(2 * Minute, Fire)]]);
        Assert.That(hits.SpellBeforeAll([new SeenHits.Deeds(0, "a", [Minute + delay]), new SeenHits.Deeds(0, "a", [2 * Minute + delay])]), Is.EqualTo(spell));
    }

    [Test]
    public void AJumpOfWhoIsThrownIsNotItsOwn()
    {
        var spells = Substitute.For<IDbcSpellService>();
        spells.Exists(Arg.Any<uint>()).Returns(true);
        spells.GetSpellEffectsCount(Arg.Any<uint>()).Returns(1);
        spells.GetSpellEffectType(Fire, 0).Returns(SpellEffectType.KnockBack);
        var hits = new SeenHits([[Hit(Minute, Fire), Hit(2 * Minute, Spread)]]);
        Assert.That(hits.ThrownIn(new SeenHits.Deeds(0, "a", [Minute + 100, Minute + 5000, 2 * Minute + 100]), spells), Is.EqualTo(1));
    }

    [Test]
    public void ASeriesCanBeginLater()
    {
        long[] hits = [.. Enumerable.Range(1, 5).Select(i => (long)i * Minute)];
        var cause = CauseOf(hits.Select(time => Hit(time, Fire)), [.. hits.SelectMany(h => Enumerable.Range(0, 4).Select(i => h + 2500 + i * 1200))]);
        Assert.That((cause?.Answers, cause?.InSeries), Is.EqualTo((5, 4)));
        Assert.That(CauseOf(hits.Select(time => Hit(time, Fire)), [.. hits.Select(h => h + 2500)]), Is.Null);
    }

    [Test]
    public void OneHitStartsASeries()
    {
        long[] hits = [.. Enumerable.Range(1, 5).Select(i => (long)i * Minute)];
        var cause = CauseOf(hits.Select(time => Hit(time, Fire)), [.. hits.SelectMany(h => Enumerable.Range(1, 12).Select(i => h + i * 500))]);
        Assert.That((cause?.Answers, cause?.InSeries), Is.EqualTo((5, 12)));
    }
}
