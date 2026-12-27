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

    private static IWDC Rows(params Dictionary<string, int>[] values)
    {
        var rows = values.Select(value =>
        {
            var row = Substitute.For<IWdcIterator>();
            row.GetInt(Arg.Any<string>()).Returns(call => value[call.Arg<string>()]);
            row.GetUInt(Arg.Any<string>()).Returns(call => (uint)value[call.Arg<string>()]);
            return row;
        }).ToList();
        var table = Substitute.For<IWDC>();
        table.RecordCount.Returns((uint)rows.Count);
        table.GetEnumerator().Returns(_ => ((IEnumerable<IWdcIterator>)rows).GetEnumerator());
        return table;
    }

    private static Dictionary<string, int> Segment(int kit, int order, int animation, int loopTo, int config) => new()
    {
        ["ParentAnimKitID"] = kit, ["OrderIndex"] = order, ["AnimID"] = animation, ["LoopToSegmentIndex"] = loopTo, ["AnimKitConfigID"] = config
    };

    private static Dictionary<string, int> Part(int config, int boneSet) => new() { ["ParentAnimKitConfigID"] = config, ["AnimKitBoneSetID"] = boneSet };

    private const int Whole = 342, Upper = 348, Both = 361, Head = 382;

    private static AnimKitStore.State StateOf(params Dictionary<string, int>[] segments)
    {
        var store = new AnimKitStore(Rows(segments), Rows(Part(Whole, 0), Part(Upper, 1), Part(Both, 1), Part(Both, 0), Part(Head, 4)));
        Assert.IsTrue(store.TryGetState(1, out var state));
        return state;
    }

    [Test]
    public void KitOfOneSegmentIsItsState() =>
        Assert.AreEqual(new AnimKitStore.State(104, -1), StateOf(Segment(1, 0, 104, 0, Both)));

    [Test]
    public void StateIsTheSegmentWhichLasts() =>
        Assert.AreEqual(new AnimKitStore.State(149, -1), StateOf(Segment(1, 1, 149, 1, Whole), Segment(1, 0, 148, -1, Whole)));

    [Test]
    public void ArmsHaveTheirOwnState() =>
        Assert.AreEqual(new AnimKitStore.State(102, 806), StateOf(Segment(1, 0, 806, 0, Upper), Segment(1, 1, 102, 1, Whole)));

    [Test]
    public void RoundOfSegmentsIsTheOneItGoesBackTo() =>
        Assert.AreEqual(new AnimKitStore.State(64, -1), StateOf(Segment(1, 0, 64, -1, Whole), Segment(1, 1, 185, -1, Whole), Segment(1, 2, 65, 0, Whole)));

    [Test]
    public void HeadAloneDoesNotMoveTheBody() =>
        Assert.AreEqual(new AnimKitStore.State(-1, -1), StateOf(Segment(1, 0, 20, 0, Head)));

    [Test]
    public void UnknownKitHasNoAnimation()
    {
        Assert.IsFalse(new AnimKitStore(Segments((610, 60))).TryGetAnimation(1, out _));
        Assert.IsFalse(new AnimKitStore().TryGetAnimation(610, out _));
    }
}
