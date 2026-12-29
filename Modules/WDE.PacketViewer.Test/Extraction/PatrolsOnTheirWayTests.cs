using System.Linq;
using System.Numerics;
using NUnit.Framework;
using WDE.PacketViewer.Extraction;

namespace WDE.PacketViewer.Test.Extraction;

public class PatrolsOnTheirWayTests
{
    private static readonly Vector3[] Path = [new(0, 0, 0), new(100, 0, 0), new(100, 100, 0)];

    private static float? YardsOf(params (float X, float Y)[] places) => PatrolsOnTheirWay.YardsFrom([.. places.Select(p => new Vector3(p.X, p.Y, 0))], Path);

    [Test]
    public void AWalkerIsBetweenThePoints()
    {
        Assert.That(YardsOf((40, 0), (60, 1), (100, 50)), Is.EqualTo(1).Within(0.01));
        Assert.That(YardsOf((40, 0), (60, 10), (100, 50)), Is.Null);
    }

    [Test]
    public void ItGoesBackToTheFirstPoint() => Assert.That(YardsOf((60, 60), (50, 50)), Is.EqualTo(0).Within(0.01));

    [Test]
    public void ASinglePlaceHasToBeExact()
    {
        Assert.That(YardsOf((40, 0.2f)), Is.EqualTo(0.2f).Within(0.01));
        Assert.That(YardsOf((40, 1)), Is.Null);
        Assert.That(YardsOf((40, 1), (40, 1)), Is.Null);
    }
}
