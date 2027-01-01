using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using WDE.PacketViewer.Extraction.Combat;
using WDE.PacketViewer.Mcp.SniffEvents;
using WowPacketParser.Proto;

namespace WDE.PacketViewer.Test.Extraction;

[FixtureLifeCycle(LifeCycle.InstancePerTestCase)]
public class FightsWithoutEnemyTests
{
    private const uint Eat = 49334;
    private const string Geist = "geist", Corpse = "corpse", Player = "player";
    private readonly List<SniffEvent> events = [];
    private readonly MeleeLog melee = new();

    private void Add(SniffEventType type, long time, string? target = null, string guid = Geist, bool? inCombat = null) => events.Add(new SniffEvent
    {
        Type = type, TimeMs = time, Packet = events.Count, Guid = guid, Entry = guid == Geist ? 27533u : null, ObjectType = UniversalHighGuid.Creature, Spell = Eat, Target = target, InCombat = inCombat
    });

    /// <summary>It casts, has the flag for some seconds, and does something then.</summary>
    private void Meals(int count, string target = Corpse, int lastsMs = 7000)
    {
        for (int i = 0; i < count; ++i)
        {
            Add(SniffEventType.SpellCast, i * 30_000, target);
            Add(SniffEventType.CombatEnter, i * 30_000);
            Add(SniffEventType.Emote, i * 30_000 + 2000, inCombat: true);
            Add(SniffEventType.CombatExit, i * 30_000 + lastsMs);
        }
    }

    private int Fights()
    {
        FightsWithoutEnemy.Mark(events, melee, guid => guid != Player, (_, _) => { });
        return events.Count(e => e.Type == SniffEventType.CombatEnter);
    }

    [Test]
    public void WhoEatsACorpseDoesNotFight()
    {
        Meals(4);
        Assert.That(Fights(), Is.Zero);
        Assert.That(events.Count(e => e.Type == SniffEventType.CombatFlagOfSpell), Is.EqualTo(4));
        Assert.That(events.Count(e => e.Type == SniffEventType.CombatExit), Is.Zero);
        Assert.That(events.Any(e => e.InCombat == true), Is.False);
    }

    [TestCase(2, Corpse, 7000, Description = "too few to know")]
    [TestCase(4, Player, 7000)]
    [TestCase(4, Corpse, 20_000, Description = "a fight can last that long")]
    public void OthersFight(int count, string target, int lastsMs)
    {
        Meals(count, target, lastsMs);
        Assert.That(Fights(), Is.EqualTo(count));
    }

    [Test]
    public void WhoIsHitFights()
    {
        Meals(4);
        for (int i = 0; i < 4; ++i)
            melee.Add(Player, Geist, i * 30_000 + 1000);
        Assert.That(Fights(), Is.EqualTo(4));
    }

    [Test]
    public void ARealFightBesideThemStays()
    {
        Meals(5);
        Add(SniffEventType.AiReaction, 200_000);
        Add(SniffEventType.SpellCast, 200_000, Corpse);
        Add(SniffEventType.CombatEnter, 200_000);
        Add(SniffEventType.CombatExit, 205_000);
        Assert.That(Fights(), Is.EqualTo(1));
    }

    [Test]
    public void TheFlagGoesOnWhenItWasOutOfSight()
    {
        Meals(4);
        Add(SniffEventType.SpellCast, 200_000, Corpse);
        Add(SniffEventType.CombatEnter, 200_000);
        Add(SniffEventType.OutOfRange, 202_000);
        Add(SniffEventType.InRange, 204_000, inCombat: true);
        Add(SniffEventType.CombatExit, 206_000);
        Assert.That(Fights(), Is.Zero);
        Assert.That(events[^1].Type, Is.EqualTo(SniffEventType.CombatFlagEnd));
        Assert.That(events[^2].InCombat, Is.Null);
    }
}
