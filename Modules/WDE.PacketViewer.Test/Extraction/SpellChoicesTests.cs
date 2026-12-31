using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using WDE.PacketViewer.Extraction.Combat;

namespace WDE.PacketViewer.Test.Extraction;

public class SpellChoicesTests
{
    private const int Pause = 3600;

    private static IReadOnlyList<SpellChoice> Find(IEnumerable<(uint Spell, int Time)> casts) => SpellChoices.Find([casts.OrderBy(c => c.Time).Select(c => new TimedCast(c.Spell, c.Time)).ToList()]);

    [Test]
    public void ARandomSpellOfOneTimerIsAChoice()
    {
        var found = Find(new uint[] { 1, 1, 2, 1, 2, 2, 2, 1, 1, 2, 1, 1 }.Select((spell, i) => (spell, i * Pause)));
        Assert.That(found.Single().Spells, Is.EqualTo(new[] { 1u, 2u }));
        Assert.That(found.Single().Pauses, Is.All.EqualTo(Pause));
    }

    [TestCase(new uint[] { 1, 2, 2, 1, 2, 2, 1, 2, 2, 1, 2, 2 }, new uint[] { 1, 2, 2 })]
    [TestCase(new uint[] { 1, 1, 2, 1, 2, 2, 2, 1, 1, 2, 1, 1 }, new uint[0])]
    public void TheSameOrderAgainAndAgainIsARound(uint[] casts, uint[] round) =>
        Assert.That(Find(casts.Select((spell, i) => (spell, i * Pause))).Single().Round, Is.EqualTo(round));

    [TestCase(2400, 1)]
    [TestCase(900, 0, Description = "two timers can make such a short pause")]
    public void AWideTimerOfManySpellsIsAChoice(int shortest, int found)
    {
        int[] pauses = [shortest, 3600, 4800, 4900, 6100, 7300, 3700, 4800];
        int time = 0;
        Assert.That(Find(Enumerable.Range(0, 48).Select(i => ((uint)(i * i / 3 % 5 + 1), time += pauses[i % pauses.Length]))).Count, Is.EqualTo(found));
    }

    [TestCase(8500, 60, 1)]
    [TestCase(4000, 60, 0, Description = "two timers can make such a short pause")]
    [TestCase(8500, 25, 0, Description = "can be an accident")]
    public void AWideTimerOfTwoSpellsIsAChoice(int shortest, int casts, int found)
    {
        int[] pauses = [shortest, 20700, 14600, 12100, 19500, 9700, 15800, 18300];
        int time = 0;
        Assert.That(Find(Enumerable.Range(0, casts).Select(i => ((uint)(i * i / 3 % 5 / 3 + 1), time += pauses[i % pauses.Length]))).Count, Is.EqualTo(found));
    }

    [Test]
    public void TwoTimersWhichKeepTheirDistanceAreNoChoice() =>
        Assert.That(Find(Enumerable.Range(0, 60).Select(i => ((uint)(i % 2 + 1), i * 3500 + (i % 7 == 0 ? 2500 : 0)))).Where(c => c.Round.Count == 0), Is.Empty);

    [TestCase(20, true)]
    [TestCase(5, false, Description = "can be an accident")]
    public void SpellsWhichTakeTurnsAreARound(int casts, bool isRound) =>
        Assert.That(Find(Enumerable.Range(0, casts).Select(i => ((uint)(i % 2 + 1), i * Pause))).SelectMany(c => c.Round), Is.EqualTo(isRound ? new uint[] { 1, 2 } : []));

    [Test]
    public void OneAfterTheOtherOnceIsNoRound() =>
        Assert.That(SpellChoices.Find([.. Enumerable.Repeat<IReadOnlyList<TimedCast>>([new TimedCast(1, 0), new TimedCast(2, Pause)], 10)]), Is.Empty);

    [Test]
    public void TwoTimersAreNoChoice() =>
        Assert.That(Find(Enumerable.Range(0, 20).Select(i => (1u, i * Pause)).Concat(Enumerable.Range(0, 15).Select(i => (2u, i * 5000 + 700)))), Is.Empty);
}
