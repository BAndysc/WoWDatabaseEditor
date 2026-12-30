using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using WDE.PacketViewer.Mcp.SniffEvents;

namespace WDE.PacketViewer.Test.Extraction;

public class SniffCrowdTests
{
    private static SniffEvent Event(SniffEventType type, string who, string? target = null) => new() { Type = type, Guid = who, Target = target };

    [TestCase(SniffEventType.Move, null, false)]
    [TestCase(SniffEventType.Emote, null, false)]
    [TestCase(SniffEventType.Chat, null, true)]
    [TestCase(SniffEventType.SpellCast, null, true)]
    [TestCase(SniffEventType.AuraApplied, "somebody", true)]
    [TestCase(SniffEventType.AuraApplied, "somebody", false, 0, Description = "it had the aura before")]
    public void OnlyWhoDoesSomethingStays(SniffEventType type, string? target, bool stays, int afterMs = 5000)
    {
        List<SniffEvent> events = [Event(SniffEventType.InRange, "citizen"), Event(type, "citizen", target)];
        events[1].TimeMs = afterMs;
        Assert.That(SniffCrowd.LeaveOut(events, new HashSet<string>()), Has.Count.EqualTo(stays ? 2 : 0));
    }

    [Test]
    public void WhoIsATargetOrSummonedStays()
    {
        List<SniffEvent> events = [Event(SniffEventType.Move, "victim"), Event(SniffEventType.SpellCast, "mage", "victim"), Event(SniffEventType.Spawn, "guardian"), Event(SniffEventType.Spawn, "rat")];
        Assert.That(SniffCrowd.LeaveOut(events, new HashSet<string> { "guardian" }).Select(e => e.Guid), Is.EqualTo(new[] { "victim", "mage", "guardian" }));
    }
}
