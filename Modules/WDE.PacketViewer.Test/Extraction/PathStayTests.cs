using System.Numerics;
using NUnit.Framework;
using WDE.PacketViewer.Extraction.Movement;

namespace WDE.PacketViewer.Test.Extraction;

public class PathStayTests
{
    private static uint? Wait(uint known, params long[] ms) => new PathStay(Vector3.Zero, ms).WaitInsteadOf(known);

    [Test]
    public void AnotherTimeIsCorrected()
    {
        Assert.That(Wait(6000, 14_700, 15_000), Is.EqualTo(15_000));
        Assert.That(Wait(0, 4_900, 5_000, 5_100), Is.EqualTo(5_000));
    }

    [Test]
    public void ALateServerIsNoDifference()
    {
        Assert.That(Wait(5000, 5_300, 6_200), Is.Null);
        Assert.That(Wait(60_000, 62_000, 65_000), Is.Null);
        Assert.That(Wait(0, 300, 400), Is.Null);
    }

    [Test]
    public void OnlyAStayWhichIsAlwaysTheSameTells()
    {
        Assert.That(Wait(6000, 15_000), Is.Null);
        Assert.That(Wait(6000, 9_000, 15_000), Is.Null);
    }

    [Test]
    public void AStayWhichIsNeverThatShortIsCorrected()
    {
        Assert.That(Wait(5000, 10_500, 13_000, 15_000), Is.EqualTo(13_000));
        Assert.That(Wait(5000, 5_800, 13_000, 15_000), Is.Null, "one is about right");
        Assert.That(Wait(5000, 10_500, 13_000, 60_000), Is.Null, "something held it");
        Assert.That(Wait(5000, 10_500, 13_000, 15_000, 180_000), Is.EqualTo(15_000), "something held it once");
        Assert.That(Wait(5000, 10_500, 13_000, 60_000, 180_000), Is.Null);
        Assert.That(Wait(20_000, 10_500, 13_000, 15_000), Is.Null, "something sent it on");
    }
}
