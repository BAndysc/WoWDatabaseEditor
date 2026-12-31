extern alias parser;
using System.Linq;
using NSubstitute;
using NUnit.Framework;
using WDE.Common.Services;
using WDE.SniffRenderer.Rendering;
using Written = parser::WowPacketParser.Proto;

namespace WDE.MapSpawns.Test;

public class ReplayCastFilterTests
{
    private const uint Fireball = 133, Healthstone = 6262, QuestSpell = 71689;

    private static readonly Written.UniversalGuid Mage = SniffPackets.Player(1);
    private static readonly Written.UniversalGuid Enemy = SniffPackets.Creature(1234, 2);

    private static void Cast(Written.PacketHolder p, Written.UniversalGuid caster, uint spell) =>
        p.SpellGo = new Written.PacketSpellGo { Data = new Written.PacketSpellData { Caster = caster, Spell = spell } };

    private static SniffReplay Sniff() => new SniffPackets()
        .Create(0, Mage, 100, 100, 10)
        .Create(0, Enemy, 110, 100, 10)
        .Add(1000, p => Cast(p, Mage, Fireball))
        .Add(2000, p => Cast(p, Mage, QuestSpell))
        .Add(3000, p => p.ClientUseItem = new Written.PacketClientUseItem { SpellId = Healthstone })
        .Add(3100, p => Cast(p, Mage, Healthstone))
        .Add(4000, p => Cast(p, Enemy, Fireball))
        .Build();

    private static ReplayCastFilter Filter(SniffReplay replay, bool showClassSpells)
    {
        var spells = Substitute.For<IDbcSpellService>();
        spells.GetSpellFamily(Fireball).Returns(SpellFamily.Mage);
        spells.GetSpellFamily(Healthstone).Returns(SpellFamily.Warlock);
        spells.GetSpellFamily(QuestSpell).Returns(SpellFamily.Generic);
        return new ReplayCastFilter(replay, spells) { ShowClassSpells = showClassSpells };
    }

    [Test]
    public void OnlyTheClassSpellsOfPlayersAreHidden()
    {
        var replay = Sniff();
        var filter = Filter(replay, false);
        Assert.That(replay.SpellCasts.Select(c => filter.Hides(c.Caster, c.Spell)), Is.EqualTo(new[] { true, false, false, false }),
            "the attack, the spell of a quest, the one of an item, and the same attack of a creature");
    }

    [Test]
    public void EverythingIsShownAtFirst()
    {
        var replay = Sniff();
        var filter = Filter(replay, true);
        Assert.That(replay.SpellCasts.Any(c => filter.Hides(c.Caster, c.Spell)), Is.False);
    }

    [Test]
    public void AurasOfTheClassAreHiddenOnThePlayerOnly()
    {
        var replay = Sniff();
        var filter = Filter(replay, false);
        var (player, creature) = (replay.SpellCasts[0].Caster, replay.SpellCasts[3].Caster);
        Assert.That((filter.HidesAura(player, Fireball), filter.HidesAura(player, QuestSpell), filter.HidesAura(creature, Fireball)), Is.EqualTo((true, false, false)));
    }

    [Test]
    public void AnAreaOfASpellWhichACreatureCastsTooStays()
    {
        var filter = Filter(Sniff(), false);
        Assert.That(filter.HidesArea(Fireball), Is.False);
    }
}
