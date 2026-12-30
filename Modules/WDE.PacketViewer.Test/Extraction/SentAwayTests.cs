using NUnit.Framework;
using WDE.PacketViewer.Extraction;
using WDE.PacketViewer.Mcp.SniffEvents;

namespace WDE.PacketViewer.Test.Extraction;

public class SentAwayTests
{
    [TestCase(10_000, 13_000, 4000, true)]
    [TestCase(1000, 4000, 4000, false, Description = "nobody knows if it stood there before")]
    [TestCase(10_000, 30_000, 4000, false, Description = "it goes much later")]
    [TestCase(10_000, 13_000, 0, false, Description = "it only turned")]
    public void WhoGoesAfterItsCreditIsNoPatrol(long credit, long leaves, int duration, bool isSent)
    {
        SniffEvent[] events =
        [
            new() { Type = SniffEventType.InRange, TimeMs = 0 }, new() { Type = SniffEventType.SpellCast, Spell = 49093, TimeMs = credit },
            new() { Type = SniffEventType.Move, TimeMs = leaves, DurationMs = (uint)duration }
        ];
        Assert.That(SentAway.IsSent(events, [credit]), Is.EqualTo(isSent));
        Assert.That(SentAway.IsSent(events, [credit + 5000]), Is.False);
    }

    [Test]
    public void WhoWalkedBeforeWalksOnItsOwn()
    {
        SniffEvent[] events =
        [
            new() { Type = SniffEventType.InRange, TimeMs = 0 }, new() { Type = SniffEventType.Move, TimeMs = 5000, DurationMs = 3000 },
            new() { Type = SniffEventType.SpellCast, Spell = 1, TimeMs = 10_000 }, new() { Type = SniffEventType.Move, TimeMs = 12_000, DurationMs = 3000 }
        ];
        Assert.That(SentAway.IsSent(events, [10_000]), Is.False);
    }

    [TestCase(10_000, 21_000, true)]
    [TestCase(10_000, 60_000, false, Description = "it vanishes much later")]
    [TestCase(1000, 21_000, false, Description = "the credit was long before")]
    public void WhoIsFreedLeavesAndVanishes(long credit, long vanishes, bool isSent)
    {
        SniffEvent[] events =
        [
            new() { Type = SniffEventType.InRange, TimeMs = 0 }, new() { Type = SniffEventType.Move, TimeMs = 12_000, DurationMs = 800 },
            new() { Type = SniffEventType.Move, TimeMs = 15_000, DurationMs = 5000 }, new() { Type = SniffEventType.Despawn, TimeMs = vanishes }
        ];
        Assert.That(SentAway.IsSent(events, [credit]), Is.EqualTo(isSent));
    }
}
