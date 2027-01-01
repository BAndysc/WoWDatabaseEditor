using System.Collections.Generic;
using System.Linq;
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

    [TestCase(200, 2)]
    [TestCase(4000, 0, Description = "long after them: the player takes quests all the time")]
    public void EachQuestCanBeACause(long delay, int causes)
    {
        SniffEvent Accept(long time, uint quest) => new() { Type = SniffEventType.QuestAccept, Guid = "bunny", Entry = Bunny, ObjectType = UniversalHighGuid.Creature, Quest = quest, TimeMs = time };
        var found = DeedCause.Find([EventsOfEntry.Of([Accept(1000, 7), Cast(1000 + delay), Accept(50000, 8), Cast(50000 + delay)], Bunny)], [SniffEventType.SpellCast]);
        Assert.That(found, Has.Count.EqualTo(causes));
    }

    [Test]
    public void AttacksAreNoCause()
    {
        SniffEvent hit = new() { Type = SniffEventType.SpellCast, Guid = "player", ObjectType = UniversalHighGuid.Player, Spell = 116, Target = "bunny", TimeMs = 1000 };
        SniffEvent fight = new() { Type = SniffEventType.CombatEnter, Guid = "bunny", Entry = Bunny, ObjectType = UniversalHighGuid.Creature, TimeMs = 1100 };
        Assert.That(Find(hit, Cast(1200))?.Trigger.Description, Is.EqualTo("the player casts 116 on it"));
        Assert.That(Find(hit, fight, Cast(1200)), Is.Null);
    }

    /// <summary>When the quest is complete the creature does the same without a credit.</summary>
    [Test]
    public void ThePlayWithTheCreditIsTheExample()
    {
        SniffEvent Hit(long time) => new() { Type = SniffEventType.SpellCast, Guid = "player", ObjectType = UniversalHighGuid.Player, Spell = 116, Target = "bunny", TimeMs = time };
        SniffEvent credit = new() { Type = SniffEventType.QuestKillCredit, TimeMs = 20050 };
        Assert.That(Find(Hit(1000), Cast(1100), Hit(20000), credit, Cast(20100), Hit(40000), Cast(40100))?.Trigger.TimeMs, Is.EqualTo(20000));
    }

    /// <summary>A cannon which the player drives hits them: each dies by its own spell, and gives a credit.</summary>
    [TestCase(50, 2)]
    [TestCase(5000, null, Description = "nobody gets anything for the hit")]
    public void AHitWithACreditIsACauseAlsoInAFight(long creditAfter, int? times)
    {
        const uint own = 7;
        SniffEvent Hit(long time) => new() { Type = SniffEventType.SpellCast, Guid = "cannon", Entry = 38526, ObjectType = UniversalHighGuid.Vehicle, ByPlayer = true, Spell = 72207, Targets = ["bunny"], TimeMs = time };
        SniffEvent Credit(long time) => new() { Type = SniffEventType.QuestKillCredit, Id = 38536, TimeMs = time };
        SniffEvent Dies(long time) { var cast = Cast(time); cast.InCombat = true; return cast; }
        SniffEvent[] events = [Hit(1000), Dies(1050), Credit(1000 + creditAfter), Hit(20000), Dies(20050), Credit(20000 + creditAfter)];
        var found = DeedCause.OfCreditedHits(EventsOfEntry.Of(events, Bunny), new HashSet<uint> { own }).ToList();
        Assert.That(found is [var cause] ? cause.Times : (int?)null, Is.EqualTo(times));
        Assert.That(DeedCause.OfCreditedHits(EventsOfEntry.Of(events, Bunny), new HashSet<uint> { 38536 }), Is.Empty, "the death gives it");
    }

    private static DeedCause? Find(params SniffEvent[] events) => DeedCause.Find([EventsOfEntry.Of(events, Bunny)], new HashSet<SniffEventType> { SniffEventType.SpellCast }) is [var cause, ..] ? cause : null;
}
