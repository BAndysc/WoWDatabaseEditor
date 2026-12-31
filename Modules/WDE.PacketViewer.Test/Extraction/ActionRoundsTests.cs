using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using WDE.PacketViewer.Extraction.Combat;
using WDE.PacketViewer.Extraction.Verification;

namespace WDE.PacketViewer.Test.Extraction;

public class ActionRoundsTests
{
    private const int Blow = 1200, Rest = 4900;

    private static List<int> Pauses(params int[] rounds) => [.. rounds.SelectMany(times => Enumerable.Repeat(Blow, times - 1).Append(Rest))];

    [Test]
    public void FourBlowsAndARest()
    {
        var rounds = ActionRounds.Find([Pauses(2, 4, 4, 4, 7, 4, 4)])!.Value;
        Assert.That(rounds, Is.EqualTo(new ActionRounds(4, new TimeRange(Blow, Blow), new TimeRange(Rest, Rest), 6)));
        Assert.That(rounds.DelayOf(3), Is.EqualTo(3 * Blow));
        Assert.That(rounds.Cycle, Is.EqualTo(new TimeRange(3 * Blow + Rest, 3 * Blow + Rest)));
    }

    [TestCase(new[] { 4, 4, 4 }, Description = "too few")]
    [TestCase(new[] { 4, 2, 7, 5, 3, 6, 9, 11 }, Description = "each has another length")]
    [TestCase(new[] { 1, 1, 1, 1, 1, 1, 1 }, Description = "one timer")]
    public void NoRounds(int[] rounds) => Assert.That(ActionRounds.Find([Pauses(rounds)]), Is.Null);

    [Test]
    public void ALongInterruptionIsNoRest() =>
        Assert.That(ActionRounds.Find([[.. Pauses(4, 4, 4, 4, 4, 4, 4), 300_000, .. Pauses(4, 4, 4)]])!.Value.Rest, Is.EqualTo(new TimeRange(Rest, Rest)));

    [Test]
    public void APacketCanBeLate() =>
        Assert.That(ActionRounds.Find([[.. Pauses(4, 4, 4, 4, 4, 4, 4, 4, 4, 4), 1800, 600, Blow, Rest]])!.Value, Is.EqualTo(new ActionRounds(4, new TimeRange(Blow, Blow), new TimeRange(Rest, Rest), 10)));

    [Test]
    public void AWideTimerHasNoRounds() => Assert.That(ActionRounds.Find([[.. Enumerable.Range(0, 60).Select(i => 5000 + i * 37 % 60 * 100)]]), Is.Null);
}
