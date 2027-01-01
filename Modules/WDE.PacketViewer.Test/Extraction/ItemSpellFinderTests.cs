using System.Linq;
using NUnit.Framework;
using WDE.PacketViewer.Extraction;
using WDE.PacketViewer.Mcp.SniffEvents;
using WowPacketParser.Proto;

namespace WDE.PacketViewer.Test.Extraction;

public class ItemSpellFinderTests
{
    private const string Player = "P", Kobold = "K";
    private const uint Whip = 78315, Whipped = 78317, Subdued = 78327, Talent = 5, Entry = 11915, Credit = 42024, Quest = 26066;

    private static SniffEvent Click(int time) => new() { Packet = time, TimeMs = time, Type = SniffEventType.PlayerUseItem, Spell = Whip };

    private static SniffEvent Cast(int time, uint spell, string by = Player) =>
        new() { Packet = time, TimeMs = time, Type = SniffEventType.SpellCast, Spell = spell, Guid = by, Target = Kobold };

    private static ItemSpell Find(params SniffEvent[] events) =>
        ItemSpellFinder.Find([new SniffEvent { Type = SniffEventType.Spawn, Guid = Kobold, Entry = Entry }, .. events], Player, (_, other) => other == Talent).Single();

    [Test]
    public void AnItemCanHaveSeveralResults()
    {
        // the casts of the script come before the one of the item
        var item = Find(Click(1000), Cast(1290, Whipped), Cast(1300, Whip), Click(3000), Cast(3290, Whipped), Cast(3300, Whip),
            Click(5000), new SniffEvent { Packet = 5290, TimeMs = 5290, Type = SniffEventType.QuestKillCredit, Id = Credit, Quest = Quest }, Cast(5295, Subdued), Cast(5300, Whip), Click(7000), Cast(7300, Whip));
        Assert.That(item.Uses, Is.EqualTo(4));
        Assert.That(item.Results.Select(r => (r.Count, r.Casts.Single(), r.Credits.Count)), Is.EqualTo(new[] { (2, Whipped, 0), (1, Subdued, 1) }));
        Assert.That(item.Results[1].Credits[0], Is.EqualTo(new ItemSpellCredit(Credit, Quest)));
        Assert.That(item.Results[0].Targets, Is.EqualTo(new[] { Entry }));
    }

    [Test]
    public void OthersTalentsAndLaterCastsAreNoResult() =>
        Assert.That(Find(Click(1000), Cast(1290, Whipped, "other player"), Cast(1295, Talent), Cast(1300, Whip), Cast(1900, Subdued)).Results, Is.Empty);

    [Test]
    public void TwoClicksDuringOneCastAreOneUse() => Assert.That(Find(Click(1000), Click(1100), Cast(1300, Whip)).Uses, Is.EqualTo(1));

    [Test]
    public void TheSceneIsFromTheFirstAnswerToTheLast()
    {
        var item = ItemSpellFinder.Find([new SniffEvent { Type = SniffEventType.Spawn, Guid = Kobold, Entry = Entry, ObjectType = UniversalHighGuid.Creature }, Click(1000), Cast(1290, Whipped), Cast(1300, Whip),
            new SniffEvent { Packet = 1310, TimeMs = 1310, Type = SniffEventType.QuestKillCredit, Id = Credit, Quest = Quest }], Player, (_, _) => false).Single();
        var play = item.Results[0].Plays.Single();
        Assert.That((play.Entry, play.Range.FromPacket, play.Range.ToPacket, play.Range.Actors.Single()), Is.EqualTo((Entry, 1290, 1310, Kobold)));
    }
}
