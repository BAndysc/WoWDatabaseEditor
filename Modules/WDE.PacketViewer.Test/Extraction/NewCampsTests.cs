using System.Linq;
using System.Numerics;
using NUnit.Framework;
using WDE.PacketViewer.Extraction;

namespace WDE.PacketViewer.Test.Extraction;

public class NewCampsTests
{
    [TestCase(3, 10, 3)]
    [TestCase(2, 10, null, Description = "too few entries")]
    [TestCase(3, 100, null, Description = "too far away")]
    public void ManyNewEntriesTogetherAreACamp(int others, float yards, int? expected)
    {
        var place = At(1, 0);
        var camps = new NewCamps([place, At(1, 5), .. Enumerable.Range(2, others).SelectMany(entry => new[] { At((uint)entry, yards), At((uint)entry, yards + 1) })]);
        Assert.That(camps.OthersAround(place), Is.EqualTo(expected));

        static NewcomerPlace At(uint entry, float x) => new(true, entry, 0, new Vector3(x, 0, 0));
    }
}
