using System.Collections.Generic;
using NUnit.Framework;
using WDE.PacketViewer.Extraction.Extractors;
using WDE.PacketViewer.Mcp.SniffEvents;
using WowPacketParser.Proto;

namespace WDE.PacketViewer.Test.Extraction;

public class DeedCauseTests
{
    private const uint Bunny = 5, Rack = 9;

    private static SniffEvent Cast(long time) => new() { Type = SniffEventType.SpellCast, Guid = "bunny", Entry = Bunny, ObjectType = UniversalHighGuid.Creature, Spell = 1, TimeMs = time };
    private static SniffEvent Use(long time) => new() { Type = SniffEventType.PlayerUseGameobject, Guid = "rack", Entry = Rack, ObjectType = UniversalHighGuid.GameObject, TimeMs = time };

    [TestCase(300, 1, Description = "at once")]
    [TestCase(3000, null, Description = "seen once, and long after it")]
    public void OnceItHasToComeAtOnce(long delay, int? times) => Assert.That(Find(Use(1000), Cast(1000 + delay))?.Times, Is.EqualTo(times));

    [Test]
    public void MostHaveTheSameCause()
    {
        Assert.That(Find(Use(1000), Cast(3000), Use(20000), Cast(22000)), Is.Not.Null.And.Matches<DeedCause>(c => c.Trigger.Description == $"the player uses gameobject {Rack}" && c is { Times: 2, All: 2 }));
        Assert.That(Find(Use(1000), Cast(3000), Cast(22000)), Is.Null);
        Assert.That(Find(Use(1000), Cast(1500), Cast(3000), Cast(4500))?.All, Is.EqualTo(1), "one deed of several casts");
    }

    [Test]
    public void AttacksAreNoCause()
    {
        SniffEvent hit = new() { Type = SniffEventType.SpellCast, Guid = "player", ObjectType = UniversalHighGuid.Player, Spell = 116, Target = "bunny", TimeMs = 1000 };
        SniffEvent fight = new() { Type = SniffEventType.CombatEnter, Guid = "bunny", Entry = Bunny, ObjectType = UniversalHighGuid.Creature, TimeMs = 1100 };
        Assert.That(Find(hit, Cast(1200))?.Trigger.Description, Is.EqualTo("the player casts 116 on it"));
        Assert.That(Find(hit, fight, Cast(1200)), Is.Null);
    }

    private static DeedCause? Find(params SniffEvent[] events) => DeedCause.Find([events], Bunny, new HashSet<SniffEventType> { SniffEventType.SpellCast });
}
