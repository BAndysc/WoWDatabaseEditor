using System.Linq;
using NSubstitute;
using NUnit.Framework;
using WDE.Common.Services;
using WDE.PacketViewer.Extraction.Extractors;
using WDE.PacketViewer.Mcp.SniffEvents;
using WDE.QueryGenerators.Base;

namespace WDE.PacketViewer.Test.Extraction;

public class BarSpellExtractorTests
{
    private const uint Bomber = 41954, Fire = 78176, Boost = 78179, Eject = 78180, Swapped = 78181, OfNewerClient = 262708;
    private const int Slots = 8;

    private static BarSpellExtractor.Bar Compare(SniffBarSpell[] seen, params CreatureBarSpell[] known)
    {
        var spells = Substitute.For<IDbcSpellService>();
        spells.Exists(Arg.Is<uint>(spell => spell != OfNewerClient)).Returns(true);
        return BarSpellExtractor.Compare(Bomber, seen, known, Slots, spells);
    }

    [Test]
    public void OnlyFreeButtonsAreFilled()
    {
        var bar = Compare([new(0, Fire), new(1, Boost), new(2, Eject)], new CreatureBarSpell(Bomber, 0, Fire), new CreatureBarSpell(Bomber, 2, 5));
        Assert.That(bar.Missing.Single(), Is.EqualTo(new CreatureBarSpell(Bomber, 1, Boost)));
        Assert.That(bar.Notes, Has.Count.EqualTo(1), "the third one has another spell in the database");
    }

    [Test]
    public void TheFirstSpellOfAButtonIsTaken()
    {
        var bar = Compare([new(0, Fire) { Packet = 1 }, new(2, Eject) { Packet = 1 }, new(0, Fire) { Packet = 2 }, new(2, Swapped) { Packet = 2 }]);
        Assert.That(bar.Missing.Select(spell => (spell.Slot, spell.Spell)), Is.EqualTo(new[] { (0, Fire), (2, Eject) }));
        Assert.That(bar.Notes.Single(), Does.Contain("swap"));
    }

    [TestCase(1, OfNewerClient)]
    [TestCase(Slots, Fire)]
    public void WhatTheDatabaseCannotKeepIsLeftOut(int slot, uint spell)
    {
        var bar = Compare([new(slot, spell)]);
        Assert.That(bar.Missing, Is.Empty);
        Assert.That(bar.Notes, Has.Count.EqualTo(1));
    }
}
