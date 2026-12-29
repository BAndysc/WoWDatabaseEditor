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

    [Test]
    public void ABuffWhichItCastsAnywayIsNotOfTheQuest() =>
        Assert.That(AcceptSpell.Find([Accept(1000), Cast(1100, Giver, Player), Cast(60000, Giver, Player)], Player), Is.Empty);
}
