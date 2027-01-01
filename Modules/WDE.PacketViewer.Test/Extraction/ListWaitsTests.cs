using System.Linq;
using NUnit.Framework;
using WDE.PacketViewer.Extraction.Verification;

namespace WDE.PacketViewer.Test.Extraction;

public class ListWaitsTests
{
    /// <summary>What the rows of a list wait, always equally long.</summary>
    private static TimeRange[] Waits(params int[] waits) => [.. waits.Select(w => new TimeRange(w, w))];

    /// <param name="waits">of the list</param>
    /// <param name="seen">when each row was seen, null = it was not</param>
    /// <param name="startsAt">of the script</param>
    private static int[] Correct(TimeRange[] waits, long?[] seen, long? startsAt = null)
    {
        var at = new TimeRange[waits.Length];
        for (int i = 0; i < waits.Length; ++i)
            at[i] = i == 0 ? waits[0] : new TimeRange(at[i - 1].Min + waits[i].Min, at[i - 1].Max + waits[i].Max);
        var rows = Enumerable.Range(0, waits.Length).Where(i => seen[i] != null).Select(i => new SeenRow(i, at[i], seen[i]!.Value)).ToList();
        var result = waits.Select(w => w.Max).ToArray();
        foreach (var change in ListWaits.Correct(waits, new SeenList("list", rows, startsAt)))
            result[change.Row] = change.After.Max;
        return result;
    }

    [Test]
    public void ARowWaitsLongerAndTheNextOnesStay() => Assert.That(Correct(Waits(0, 2000, 3000), [0, 4100, 7100]), Is.EqualTo(new[] { 0, 4000, 3000 }));

    [Test]
    public void OnlyOneRowIsLate() => Assert.That(Correct(Waits(0, 2000, 8000), [0, 5000, 10000]), Is.EqualTo(new[] { 0, 5000, 5000 }));

    [Test]
    public void WhatIsInTimeStays() => Assert.That(Correct(Waits(0, 2100, 3000), [0, 2600, 5700]), Is.EqualTo(new[] { 0, 2100, 3000 }));

    [Test]
    public void SmallDelaysAddUp() => Assert.That(Correct(Waits(0, 2000, 2000, 2000), [0, 2600, 5200, 7200]), Is.EqualTo(new[] { 0, 2000, 3000, 2000 }));

    [Test]
    public void ARowWhichWasNotSeenGivesItsWait() => Assert.That(Correct(Waits(0, 6000, 1000), [0, null, 2000]), Is.EqualTo(new[] { 0, 2000, 0 }));

    [Test]
    public void AnotherOrderIsNoMatterOfWaits() => Assert.That(Correct(Waits(0, 2000, 2000), [5000, 7000, 0]), Is.EqualTo(new[] { 0, 2000, 2000 }));

    [TestCase(null, 0)]
    [TestCase(0L, 3000, Description = "what starts it was seen")]
    public void TheFirstWaitNeedsTheStart(long? startsAt, int wait) => Assert.That(Correct(Waits(0, 2000), [3000, 5000], startsAt), Is.EqualTo(new[] { wait, 2000 }));

    [TestCase(9000, 9500)]
    [TestCase(12000, 12000)]
    public void ARandomWaitStaysRandom(int seen, int max)
    {
        TimeRange[] waits = [new(0, 0), new(5000, 9500), new(2000, 2000)];
        Assert.That(Correct(waits, [0, seen, seen + 2000]), Is.EqualTo(new[] { 0, max, 2000 }));
    }
}
