using System.Linq;
using NUnit.Framework;
using WDE.PacketViewer.Extraction;
using WDE.PacketViewer.Mcp.SniffEvents;
using WowPacketParser.Proto;

namespace WDE.PacketViewer.Test.Extraction;

public class SwitchedAurasTests
{
    private const uint Aura = 58925;

    [TestCase(true, SniffEventType.AuraRemoved, SniffEventType.AuraApplied)]
    [TestCase(false, SniffEventType.AuraRemoved, Description = "it was over")]
    [TestCase(false, SniffEventType.AuraApplied, SniffEventType.AuraRemoved)]
    [TestCase(false, SniffEventType.AuraRemoved, SniffEventType.CombatExit, SniffEventType.AuraApplied, Description = "the server gives it back after a fight")]
    [TestCase(false, SniffEventType.AuraRemoved, SniffEventType.InRange, SniffEventType.AuraApplied, Description = "it came back into sight")]
    public void OnlyWhatComesBackOnItsOwn(bool isSwitched, params SniffEventType[] types)
    {
        var events = types.Select((t, i) => new SniffEvent
        {
            Type = t, Guid = "a", ObjectType = UniversalHighGuid.Creature, TimeMs = i * 1000, Spell = t is SniffEventType.AuraApplied or SniffEventType.AuraRemoved ? Aura : null
        }).ToList();
        Assert.That(new SwitchedAuras([events]).Contains("a", Aura), Is.EqualTo(isSwitched));
    }
}
