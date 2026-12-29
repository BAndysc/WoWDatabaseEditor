using System;
using System.Linq;
using NSubstitute;
using NUnit.Framework;
using WDE.Common.Parameters;
using WDE.Common.Services;
using WDE.PacketViewer.Extraction.Extractors;
using WDE.PacketViewer.Mcp.SniffEvents;

namespace WDE.PacketViewer.Test.Extraction;

public class SeenDeedsTests
{
    [Test]
    public void TheMostFrequentFirstAndTheRestCounted()
    {
        var deeds = new SeenDeeds();
        for (uint spell = 1; spell <= 6; ++spell)
            for (int i = 0; i < spell; ++i)
                deeds.Add(new SniffEvent { Packet = (int)spell * 10 + i, Type = SniffEventType.SpellCast, Spell = spell });
        deeds.Add(new SniffEvent { Packet = 90, Type = SniffEventType.Chat, Text = "Hello" });
        deeds.Add(new SniffEvent { Packet = 91, Type = SniffEventType.Chat, Text = "Hello" });
        deeds.Add(new SniffEvent { Packet = 92, Type = SniffEventType.Emote, Emote = 0 });

        Assert.That(deeds.Packets, Is.EqualTo(new[] { 10, 20, 21, 30, 31 }));
        Assert.That(deeds.Describe(Substitute.For<IDbcSpellService>(), Substitute.For<IParameterFactory>()),
            Is.EqualTo(new[] { "Says 'Hello'", "Casts spell 6 6x, spell 5 5x, spell 4 4x, spell 3 3x and 2 more" }), "the emote 0 ends one");
    }

    [Test]
    public void SpellsOfTheDriverAreNoDeedsOfTheVehicle()
    {
        const uint ofDriver = 1, ofVehicle = 2;
        var deeds = new SeenDeeds();
        deeds.Add(new SniffEvent { Type = SniffEventType.SpellCast, Spell = ofDriver, ByPlayer = true });
        deeds.Add(new SniffEvent { Type = SniffEventType.SpellCast, Spell = ofVehicle });

        Assert.That(deeds.SpellsOfPlayer, Is.EqualTo(new[] { ofDriver }));
        Assert.That(deeds.RemoveCasts(deeds.SpellsOfPlayer), Is.EqualTo(1));
        Assert.That(deeds.Describe(Substitute.For<IDbcSpellService>(), Substitute.For<IParameterFactory>()), Is.EqualTo(new[] { "Casts spell 2 1x" }));
    }

    [TestCase(SpellAuraType.PeriodicTriggerSpell, true)]
    [TestCase(SpellAuraType.ProcTriggerSpell, false, Description = "it needs something to happen")]
    public void AnAuraWhichCastsTheSpellIsNamed(SpellAuraType type, bool isNamed)
    {
        const uint aura = 7, cast = 8;
        var spells = Substitute.For<IDbcSpellService>();
        spells.Exists(aura).Returns(true);
        spells.GetSpellEffectsCount(aura).Returns(1);
        spells.GetSpellAuraType(aura, 0).Returns(type);
        spells.GetSpellEffectTriggerSpell(aura, 0).Returns(cast);
        var deeds = new SeenDeeds();
        deeds.Add(new SniffEvent { Type = SniffEventType.SpellCast, Spell = cast });
        Assert.That(deeds.DescribeAuras(spells, [aura]).Count(), Is.EqualTo(isNamed ? 1 : 0));
    }

    [TestCase("a", "a", false, true)]
    [TestCase("a", "b", false, false, Description = "each of them cast it once")]
    [TestCase("a", "a", true, false, Description = "it had lost the aura")]
    public void AnEndlessAuraWhichIsCastAgainIsRenewed(string first, string second, bool isRemoved, bool isRenewed)
    {
        const uint aura = 7;
        var spells = Substitute.For<IDbcSpellService>();
        spells.Exists(aura).Returns(true);
        spells.GetSpellEffectsCount(aura).Returns(1);
        spells.GetSpellEffectType(aura, 0).Returns(SpellEffectType.ApplyAura);
        spells.GetSpellDuration(aura).Returns(TimeSpan.MaxValue);
        var deeds = new SeenDeeds();
        foreach (var unit in new[] { first, second })
        {
            deeds.Add(new SniffEvent { Type = SniffEventType.SpellCast, Spell = aura, Guid = unit });
            if (isRemoved)
                deeds.Add(new SniffEvent { Type = SniffEventType.AuraRemoved, Spell = aura, Guid = unit });
        }
        Assert.That(deeds.RenewedAuras(spells).Any(), Is.EqualTo(isRenewed));
    }
}
