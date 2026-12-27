using NUnit.Framework;
using TheEngine.Utils;

namespace TheEngine.Test.Utils;

public class SlotRangesTests
{
    [Test]
    public void AFreedRunIsUsedAgain()
    {
        var slots = new SlotRanges();
        Assert.AreEqual(0, slots.Allocate(3));
        Assert.AreEqual(3, slots.Allocate(2));
        Assert.AreEqual(5, slots.Allocate(4));
        slots.Free(3, 2);
        Assert.AreEqual(9, slots.Allocate(3), "too big for the gap");
        Assert.AreEqual(3, slots.Allocate(1));
        Assert.AreEqual(4, slots.Allocate(1));
        Assert.AreEqual(12, slots.End);
    }

    [Test]
    public void GapsWhichMeetAreOne()
    {
        var slots = new SlotRanges();
        for (int i = 0; i < 4; ++i)
            slots.Allocate(2);
        slots.Free(4, 2);
        slots.Free(0, 2);
        slots.Free(2, 2);
        Assert.AreEqual(0, slots.Allocate(6));
        slots.Free(6, 2);
        Assert.AreEqual(6, slots.Allocate(5), "grows from the gap at the end");
        Assert.AreEqual(11, slots.End);
    }

    [Test]
    public void NothingIsHandedOutTwice()
    {
        var slots = new SlotRanges();
        var random = new System.Random(5);
        var held = new System.Collections.Generic.List<(int Start, int Count)>();
        var owner = new System.Collections.Generic.HashSet<int>();
        for (int step = 0; step < 5000; ++step)
        {
            if (held.Count > 0 && random.Next(100) < 48)
            {
                int which = random.Next(held.Count);
                var (start, count) = held[which];
                held.RemoveAt(which);
                for (int i = 0; i < count; ++i)
                    owner.Remove(start + i);
                slots.Free(start, count);
            }
            else
            {
                int count = random.Next(1, 20);
                int start = slots.Allocate(count);
                for (int i = 0; i < count; ++i)
                    Assert.IsTrue(owner.Add(start + i));
                held.Add((start, count));
                Assert.GreaterOrEqual(slots.End, start + count);
            }
        }
    }
}
