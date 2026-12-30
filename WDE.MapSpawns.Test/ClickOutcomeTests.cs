extern alias parser;
using NUnit.Framework;
using WDE.Common.Services;
using WDE.SniffRenderer.Rendering;
using Written = parser::WowPacketParser.Proto;

namespace WDE.MapSpawns.Test;

public class ClickOutcomeTests
{
    private const uint Board = 77848;
    private static readonly Written.UniversalGuid Player = SniffPackets.Player(1);
    private static readonly Written.UniversalGuid Wagon = SniffPackets.Vehicle(41744, 9);

    private static SniffPackets Sniff() => new SniffPackets()
        .Add(0, p => p.PlayerLogin = new Written.PacketPlayerLogin { PlayerGuid = Player })
        .Create(0, Player, 100, 100, 10)
        .Create(0, Wagon, 102, 100, 10)
        .Add(1000, p => p.SpellClick = new Written.PacketSpellClick { Target = Wagon });

    private static ClickOutcome Find(SniffReplay replay) =>
        ClickOutcome.Find(replay, 1000, replay.PlayerUpdates.GetValueAt(1000).GameObject);

    [Test]
    public void TheCastAtWhoWasClickedIsOfTheClick()
    {
        var replay = Sniff()
            .Add(1100, p => p.SpellGo = new Written.PacketSpellGo { Data = new Written.PacketSpellData { Caster = Player, Spell = 5, HitTargets = { Player } , TargetUnit = SniffPackets.Creature(1, 1) } })
            .Add(1200, p => p.SpellGo = new Written.PacketSpellGo { Data = new Written.PacketSpellData { Caster = Player, Spell = Board, TargetUnit = Wagon } })
            .Build();

        Assert.That(replay.PlayerUpdates.GetValueAt(1000).UpdateKind, Is.EqualTo(PlayerUpdateKind.SpellClicked));
        Assert.That(Find(replay).Spell, Is.EqualTo(Board));
    }

    [Test]
    public void ALateCastIsNot()
    {
        var replay = Sniff()
            .Add(3000, p => p.SpellGo = new Written.PacketSpellGo { Data = new Written.PacketSpellData { Caster = Player, Spell = Board, TargetUnit = Wagon } })
            .Build();

        Assert.That(Find(replay).IsNothing);
    }

    [TestCase(SpellTarget.UnitTargetEnemy, SpellSide.Enemies)]
    [TestCase(SpellTarget.UnitTargetAlly, SpellSide.Friends)]
    [TestCase(SpellTarget.UnitCaster, SpellSide.Anybody)]
    public void SidesOfTargets(SpellTarget target, SpellSide side) => Assert.That(target.GetSide(), Is.EqualTo(side));
}
