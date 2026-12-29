using System.Linq;
using NSubstitute;
using NUnit.Framework;
using WDE.Common.Services;
using WDE.PacketViewer.Extraction;
using WDE.PacketViewer.Mcp.SniffEvents;

namespace WDE.PacketViewer.Test.Extraction;

public class PlayerSummonsTests
{
    private static SniffObjectInfo Creature(uint entry, string? summoner, bool byPlayer) =>
        new() { Entry = entry, SummonedBy = summoner, SummonedByPlayer = byPlayer, CreatedBySpell = summoner == null ? null : 100u + entry };

    [Test]
    public void TellsClassSummonsFromTheOnesOfTheWorld()
    {
        var spells = Substitute.For<IDbcSpellService>();
        spells.GetSpellFamily(107).Returns(SpellFamily.Shaman);
        var summons = new PlayerSummons(new[]
        {
            Creature(1, "other", true), Creature(1, "me", true), // a totem
            Creature(2, "me", true), // of a quest, maybe
            Creature(3, "boss", false), Creature(4, null, false),
            Creature(5, "other", true), Creature(5, null, false), Creature(5, null, false), // mostly spawns
            Creature(7, "me", true), // of the class of the player
        }, "me", spells);

        Assert.That(summons.Of(1)?.Note, Does.Contain("Summoned by players with the spell 101"));
        Assert.That(summons.Of(1)?.Kind, Is.EqualTo(PlayerSummonKind.ProbablyOfClass));
        Assert.That(summons.Of(2)?.Note, Does.Contain("Summoned by the player with the spell 102"));
        Assert.That(summons.Of(2)?.Kind, Is.EqualTo(PlayerSummonKind.Unclear));
        Assert.That(summons.Of(7)?.Kind, Is.EqualTo(PlayerSummonKind.OfClass));
        Assert.That(new uint[] { 3, 4, 5, 6 }.Select(e => summons.Of(e)), Is.All.Null);
    }

    [Test]
    public void OwnersAreNotComparedWhenThePlayerIsUnknown()
    {
        var summons = new PlayerSummons(new[] { Creature(1, "somebody", true) }, null, Substitute.For<IDbcSpellService>());
        Assert.That(summons.Of(1)?.IsOfClass, Is.False);
    }
}
