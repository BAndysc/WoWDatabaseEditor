using System.Linq;
using NUnit.Framework;
using WDE.PacketViewer.Extraction;
using WDE.PacketViewer.Mcp.SniffEvents;
using WowPacketParser.Proto;

namespace WDE.PacketViewer.Test.Extraction;

public class SwitchedAurasTests
{
    private const uint Aura = 58925, Entry = 7;

    private static SniffEvent At(long time, SniffEventType type, string guid = "a") => new()
    {
        Type = type, Guid = guid, Entry = Entry, ObjectType = UniversalHighGuid.Creature, TimeMs = time, Spell = type is SniffEventType.AuraApplied or SniffEventType.AuraRemoved ? Aura : null
    };

    [TestCase(true, SniffEventType.AuraRemoved, SniffEventType.AuraApplied)]
    [TestCase(false, SniffEventType.AuraRemoved, Description = "it was over")]
    [TestCase(false, SniffEventType.AuraRemoved, SniffEventType.CombatExit, SniffEventType.AuraApplied, Description = "the server gives it back after a fight")]
    [TestCase(false, SniffEventType.AuraRemoved, SniffEventType.InRange, SniffEventType.AuraApplied, Description = "it came back into sight")]
    public void OnlyWhatComesBackOnItsOwn(bool isSwitched, params SniffEventType[] types) =>
        Assert.That(new SwitchedAuras([types.Select((t, i) => At(i * 1000, t)).ToList()]).Contains(Entry, Aura), Is.EqualTo(isSwitched));

    [TestCase(10000, true)]
    [TestCase(1000, false, Description = "the look of the new one")]
    public void OneLosesItAndAnotherGetsIt(long appliedAt, bool isSwitched)
    {
        SniffEvent[] events = [At(0, SniffEventType.InRange, "b"), At(appliedAt, SniffEventType.AuraApplied, "b"), At(20000, SniffEventType.AuraRemoved)];
        Assert.That(new SwitchedAuras([events]).Contains(Entry, Aura), Is.EqualTo(isSwitched));
    }

    [Test]
    public void WhatHappensInALongFightIsNoHabit()
    {
        SniffEvent[] events = [At(0, SniffEventType.CombatEnter), At(20000, SniffEventType.AuraRemoved), At(30000, SniffEventType.CombatExit), At(60000, SniffEventType.AuraApplied)];
        Assert.That(new SwitchedAuras([events]).Contains(Entry, Aura), Is.False);
    }
}
