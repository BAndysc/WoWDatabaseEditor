using NUnit.Framework;
using WDE.Common.Utils;

namespace WDE.Common.Test.Utils;

public class SortedSearchTests
{
    private static readonly long[] Times = [10, 20, 20, 30];

    [TestCase(5, 0)]
    [TestCase(10, 0)]
    [TestCase(11, 1)]
    [TestCase(20, 1)]
    [TestCase(30, 3)]
    [TestCase(31, 4)]
    public void FirstFrom(long time, int expected) => Assert.That(Times.FirstFrom(time, static t => t), Is.EqualTo(expected));

    [TestCase(5, -1)]
    [TestCase(10, 0)]
    [TestCase(20, 2)]
    [TestCase(29, 2)]
    [TestCase(long.MaxValue, 3)]
    public void LastUntil(long time, int expected) => Assert.That(Times.LastUntil(time, static t => t), Is.EqualTo(expected));

    [Test]
    public void NothingIsFoundInAnEmptyList()
    {
        long[] none = [];
        Assert.That(none.FirstFrom(1, static t => t), Is.Zero);
        Assert.That(none.LastUntil(1, static t => t), Is.EqualTo(-1));
    }
}
