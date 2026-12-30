using System.Collections.Generic;
using NUnit.Framework;
using WDE.PacketViewer.Extraction.Combat;
using WDE.PacketViewer.Extraction.Drafts;
using WDE.PacketViewer.Mcp.SniffEvents;
using WowPacketParser.Proto;

namespace WDE.PacketViewer.Test.Extraction;

public class StrangerFightsTests
{
    private const string Creature = "creature", Player = "player", Stranger = "stranger", Pet = "pet", Guard = "guard";

    private static readonly Dictionary<string, SniffObjectInfo> Objects = new()
    {
        [Creature] = new() { Guid = Creature, Entry = 1 },
        [Pet] = new() { Guid = Pet, Entry = 2, SummonedBy = Player },
        [Guard] = new() { Guid = Guard, Entry = 3 },
        [Player] = new() { Guid = Player, ObjectType = UniversalHighGuid.Player },
        [Stranger] = new() { Guid = Stranger, ObjectType = UniversalHighGuid.Player }
    };

    private static SniffEvent Cast(string caster, string target) => new() { Type = SniffEventType.SpellCast, Guid = caster, Target = target, InCombat = true };

    [TestCase(new[] { Stranger }, true)]
    [TestCase(new[] { Stranger, Player }, false)]
    [TestCase(new[] { Stranger, Pet }, false)]
    [TestCase(new[] { Guard }, false)]
    [TestCase(new string[0], false)]
    public void TellsWhoIsFoughtByOthersOnly(string[] casters, bool expected)
    {
        var events = new List<SniffEvent>();
        foreach (var caster in casters)
            events.Add(Cast(caster, Creature));

        Assert.That(StrangerFights.Find(events, new MeleeLog(), [Creature], Objects, Player).Contains(Creature), Is.EqualTo(expected));
    }

    [TestCase(Stranger, true)]
    [TestCase(Player, false)]
    public void TellsItByTheVictimToo(string victim, bool expected) =>
        Assert.That(StrangerFights.Find([Cast(Creature, victim)], new MeleeLog(), [Creature], Objects, Player).Contains(Creature), Is.EqualTo(expected));

    [Test]
    public void ABlowOfThePlayerCounts()
    {
        var melee = new MeleeLog();
        melee.Add(Player, Creature, 100);

        Assert.That(StrangerFights.Find([Cast(Stranger, Creature)], melee, [Creature], Objects, Player), Is.Empty);
    }
}
