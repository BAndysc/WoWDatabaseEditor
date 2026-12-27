using System.Collections.Generic;
using System.Linq;
using NSubstitute;
using NUnit.Framework;
using WDE.Common.DBC;
using WDE.MpqReader.DBC;

namespace WDE.MapSpawns.Test;

public class AnimKitStoreTests
{
    private static IDBC Segments(params (uint Kit, int Animation)[] segments)
    {
        var rows = segments.Select(segment =>
        {
            var row = Substitute.For<IDbcIterator>();
            row.GetUInt(1).Returns(segment.Kit);
            row.GetInt(2).Returns(segment.Animation);
            return row;
        }).ToList();
        var table = Substitute.For<IDBC>();
        table.GetEnumerator().Returns(_ => ((IEnumerable<IDbcIterator>)rows).GetEnumerator());
        return table;
    }

    [Test]
    public void KitHasTheAnimationOfItsFirstSegment()
    {
        var store = new AnimKitStore(Segments((610, 60), (610, 65), (648, 188)));
        Assert.IsTrue(store.TryGetAnimation(610, out var talk));
        Assert.AreEqual(60, talk);
        Assert.IsTrue(store.TryGetAnimation(648, out var other));
        Assert.AreEqual(188, other);
    }

    [Test]
    public void UnknownKitHasNoAnimation()
    {
        Assert.IsFalse(new AnimKitStore(Segments((610, 60))).TryGetAnimation(1, out _));
        Assert.IsFalse(new AnimKitStore().TryGetAnimation(610, out _));
    }
}
