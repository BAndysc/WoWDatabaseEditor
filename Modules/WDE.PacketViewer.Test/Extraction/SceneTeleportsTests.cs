using System.Linq;
using NSubstitute;
using NUnit.Framework;
using WDE.Common.Services;
using WDE.PacketViewer.Extraction.Drafts;
using WDE.PacketViewer.Mcp.SniffEvents;

namespace WDE.PacketViewer.Test.Extraction;

public class SceneTeleportsTests
{
    private const uint Spell = 5;

    [TestCase(SpellEffectType.TeleportUnits, 1000, false)]
    [TestCase(SpellEffectType.Leap, 1000, false, Description = "a blink")]
    [TestCase(SpellEffectType.Summon, 1000, true)]
    [TestCase(SpellEffectType.TeleportUnits, 200, true, Description = "too long ago")]
    public void ATeleportWithoutASpellIsTold(SpellEffectType effect, long castAt, bool isTold)
    {
        var spells = Substitute.For<IDbcSpellService>();
        spells.Exists(Spell).Returns(true);
        spells.GetSpellEffectsCount(Spell).Returns(1);
        spells.GetSpellEffectType(Spell, 0).Returns(effect);
        SniffEvent[] events =
        [
            new() { Type = SniffEventType.SpellCast, Spell = Spell, TimeMs = castAt, Packet = 1 },
            new() { Type = SniffEventType.PlayerTeleported, TimeMs = 1000, Packet = 2, Map = 1, Position = [1, 2, 3], Orientation = 1.5f }
        ];
        var notes = SceneTeleports.NotesOf(events, 1, 5, 400, spells).ToList();
        Assert.That(notes, Has.Count.EqualTo(isTold ? 1 : 0));
        if (isTold)
            Assert.That(notes[0], Does.Contain("on map 1 at 600 ms (packet 2)"));
    }
}
