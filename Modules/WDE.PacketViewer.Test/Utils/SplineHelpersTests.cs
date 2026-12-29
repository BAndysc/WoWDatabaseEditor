using System.Linq;
using NUnit.Framework;
using WDE.PacketViewer.Utils;
using WowPacketParser.Proto;

namespace WDE.PacketViewer.Test.Utils;

public class SplineHelpersTests
{
    private static float[] Places(UniversalSplineFlag flags, params float[] x) =>
        [.. SplineHelpers.WithoutHelpers(x.Select(p => new Vec3 { X = p }).ToArray(), flags).ToArray().Select(p => p.X)];

    [Test]
    public void ThePlacesWhichOnlyBendTheWayAreLeftOut()
    {
        Assert.That(Places(default, -2, 0, 2, 5, 5), Is.EqualTo(new float[] { 0, 2, 5 }));
        Assert.That(Places(UniversalSplineFlag.CatmullRom, 7, 0, 2, 5, 9), Is.EqualTo(new float[] { 0, 2, 5 }));
    }

    [Test]
    public void AWayWithoutThemStays()
    {
        Assert.That(Places(default, 0, 2, 4, 6), Has.Length.EqualTo(4));
        Assert.That(Places(default, 0, 3, 4, 4), Has.Length.EqualTo(4));
        Assert.That(Places(UniversalSplineFlag.CatmullRom, 0, 3), Has.Length.EqualTo(2));
    }
}
