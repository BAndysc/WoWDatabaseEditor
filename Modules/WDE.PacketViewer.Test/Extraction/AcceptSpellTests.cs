using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using WDE.PacketViewer.Extraction;
using WDE.PacketViewer.Mcp.SniffEvents;

namespace WDE.PacketViewer.Test.Extraction;

public class AcceptSpellTests
{
    private const uint Quest = 24704, AtAccept = 71453;
    private const string Player = "player", Giver = "giver";

    private static SniffEvent Accept(long time) => new() { Packet = (int)time, TimeMs = time, Type = SniffEventType.QuestAccept, Guid = Giver, Quest = Quest };

    private static SniffEvent Cast(long time, string caster, string target) => new() { Packet = (int)time, TimeMs = time, Type = SniffEventType.SpellCast, Guid = caster, Spell = AtAccept, Target = target, Targets = [target] };

    [TestCase(1140, Giver, Player, true)]
    [TestCase(9000, Giver, Player, false, Description = "much later")]
    [TestCase(900, Giver, Player, false, Description = "before it")]
    [TestCase(1140, "guard", Player, false, Description = "somebody else")]
    [TestCase(1140, Giver, "guard", false, Description = "on somebody else")]
    public void TheGiverCastsItWhenTheQuestIsAccepted(long time, string caster, string target, bool isFound)
    {
        List<SniffEvent> events = [.. new[] { Accept(1000), Cast(time, caster, target) }.OrderBy(e => e.TimeMs)];

        Assert.That(AcceptSpell.Find(events, Player).Select(s => (s.Quest, s.Spell)), Is.EqualTo(isFound ? new[] { (Quest, AtAccept) } : []));
    }

    /// <summary>The first one casts all others.</summary>
    [TestCase(1140, true)]
    [TestCase(1800, false, Description = "too late: the player casts all the time")]
    public void ThePlayerCastsOneOnTheCaster(long time, bool isFound)
    {
        var second = Cast(time, Player, Player);
        second.Spell = AtAccept + 1;
        var found = AcceptSpell.Find([Accept(1000), Cast(time, Player, Player), second], Player).ToList();
        Assert.That(found.Select(s => (s.Spell, s.IsByPlayer)), Is.EqualTo(isFound ? new[] { (AtAccept, true) } : []));
        Assert.That(AcceptSpell.Find([Accept(1000), Cast(time, Player, Player), Cast(60000, Player, Player)], Player), Is.Empty, "the player casts it at other times, too");
    }

    /// <summary>The item can cast it when the player gets it.</summary>
    [TestCase(1100, true)]
    [TestCase(900, false, Description = "before it")]
    [TestCase(5000, false, Description = "much later")]
    public void TellsIfTheQuestGivesAnItem(long time, bool comesWithItem)
    {
        var item = new SniffEvent { Packet = (int)time, TimeMs = time, Type = SniffEventType.ItemReceived };
        List<SniffEvent> events = [.. new[] { Accept(1000), item, Cast(1140, Player, Player) }.OrderBy(e => e.TimeMs)];

        Assert.That(AcceptSpell.Find(events, Player).Single().ComesWithItem, Is.EqualTo(comesWithItem));
    }

    [Test]
    public void ABuffWhichItCastsAnywayIsNotOfTheQuest() =>
        Assert.That(AcceptSpell.Find([Accept(1000), Cast(1100, Giver, Player), Cast(60000, Giver, Player)], Player), Is.Empty);
}
