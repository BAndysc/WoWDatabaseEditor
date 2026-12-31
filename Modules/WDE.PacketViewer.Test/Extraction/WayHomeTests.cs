using NUnit.Framework;
using WDE.PacketViewer.Extraction.Movement;
using WDE.PacketViewer.Mcp.SniffEvents;

namespace WDE.PacketViewer.Test.Extraction;

public class WayHomeTests
{
    [TestCase(SniffEventType.AiReaction, 5000, true)]
    [TestCase(SniffEventType.AiReaction, 100_000, false, Description = "long ago")]
    [TestCase(SniffEventType.Emote, 5000, false)]
    public void ItGoesBackAfterItSawAnEnemy(SniffEventType type, int msBefore, bool expected)
    {
        SniffEvent[] events = [new() { Packet = 1, TimeMs = 0, Type = type }, new() { Packet = 2, TimeMs = msBefore, Type = SniffEventType.Move }];
        Assert.That(WayHome.IsAfterReaction(events, 2), Is.EqualTo(expected));
    }
}
