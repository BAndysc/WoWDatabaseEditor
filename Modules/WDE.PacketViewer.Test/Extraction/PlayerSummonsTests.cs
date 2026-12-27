using System.Linq;
using NUnit.Framework;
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
        var summons = new PlayerSummons(new[]
        {
            Creature(1, "other", true), Creature(1, "me", true), // a totem
            Creature(2, "me", true), // of a quest, maybe
            Creature(3, "boss", false), Creature(4, null, false),
            Creature(5, "other", true), Creature(5, null, false), Creature(5, null, false) // mostly spawns
        }, "me");

        Assert.That(summons.NoteOf(1, out var ofClass), Does.Contain("Summoned by players with the spell 101"));
        Assert.That(ofClass, Is.True);
        Assert.That(summons.NoteOf(2, out ofClass), Does.Contain("Summoned by the player with the spell 102"));
        Assert.That(ofClass, Is.False);
        Assert.That(new uint[] { 3, 4, 5, 6 }.Select(e => summons.NoteOf(e, out _)), Is.All.Null);
    }

    [Test]
    public void OwnersAreNotComparedWhenThePlayerIsUnknown()
    {
        new PlayerSummons(new[] { Creature(1, "somebody", true) }, null).NoteOf(1, out var ofClass);
        Assert.That(ofClass, Is.False);
    }
}
