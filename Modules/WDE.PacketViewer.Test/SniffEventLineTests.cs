using System.Collections.Generic;
using NUnit.Framework;
using WDE.PacketViewer.Mcp.SniffEvents;

namespace WDE.PacketViewer.Test;

public class SniffEventLineTests
{
    private const uint Entry = 27741;
    private const string Creature = "0xF130006C5D3D397F", Player = "0x0000000001ABCDEF";

    private static string Line(SniffEventDto dto) => SniffEventLine.Of([dto], new Dictionary<string, uint> { [Creature] = Entry })[0];

    [Test]
    public void TwoObjectsWithTheSameEndGetMoreDigits()
    {
        var line = Line(new SniffEventDto { Event = new SniffEvent { Type = SniffEventType.AuraApplied, Guid = "0xF1300017000465F02", Target = "0xF1300018000465F02" } });
        Assert.That(line, Is.EqualTo("0 0.000 aura_applied #7000465F02 -> #8000465F02"));
    }

    /// <summary>The reader gives the short guid to other tools, which look in the whole sniff.</summary>
    [Test]
    public void AlsoTheOtherObjectsOfTheSniffAreToldApart()
    {
        var entries = new Dictionary<string, uint> { [Creature] = Entry, ["0xF130006C5A3D397F"] = Entry };
        Assert.That(SniffEventLine.Of([new SniffEventDto { Event = new SniffEvent { Type = SniffEventType.Death, Guid = Creature } }], entries)[0], Is.EqualTo("0 0.000 death 27741#D3D397F"));
    }

    [Test]
    public void ACastTellsWhoAndWhom()
    {
        var line = Line(new SniffEventDto
        {
            Event = new SniffEvent { Type = SniffEventType.SpellCast, Packet = 12, TimeMs = 3450, Guid = Creature, Entry = Entry, Spell = 100, Target = Player, Targets = [Player], HealthPct = 45.62f, InCombat = true },
            Name = "Grebo", SpellName = "Charge"
        });
        Assert.That(line, Is.EqualTo("12 3.450 spell_cast Grebo 27741#3D397F spell 100 (Charge) -> #ABCDEF, health 45.62%, in combat"));
    }

    [Test]
    public void AMoveTellsItsEnd()
    {
        var line = Line(new SniffEventDto
        {
            Event = new SniffEvent { Type = SniffEventType.Move, Packet = 1, TimeMs = 0, Guid = Creature, From = [1, 2, 3], Position = [4.04f, 5, 6], Points = [[1, 2, 3], [4, 5, 6]], DurationMs = 1500 }
        });
        Assert.That(line, Is.EqualTo("1 0.000 move 27741#3D397F from [1 2 3] at [4 5 6] over 2 points, for 1500ms"));
    }

    [Test]
    public void AWordOfACreatureOnItself()
    {
        var line = Line(new SniffEventDto
        {
            Event = new SniffEvent { Type = SniffEventType.Chat, Packet = 1, TimeMs = 0, Guid = Creature, Target = Creature, Text = "Go!", Emote = 5 }
        });
        Assert.That(line, Is.EqualTo("1 0.000 chat 27741#3D397F -> itself 'Go!', emote 5"));
    }
}
