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
    public void AnimationKitsWithTheirUsualPause()
    {
        var deeds = new SeenDeeds();
        for (int i = 0; i < 8; ++i)
            foreach (var sentTwice in new[] { 0, 1 })
                deeds.Add(new SniffEvent { TimeMs = i * 2000 + sentTwice, Type = SniffEventType.AnimKitOneshot, Id = 7276, Guid = "a" });
        Assert.That(deeds.Describe(Substitute.For<IDbcSpellService>(), Substitute.For<IParameterFactory>()), Is.EqualTo(new[] { "Plays the animation kits 7276 8x, mostly every 2 s" }));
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

    [TestCase(SpellFamily.DemonHunter, true, "player", true)]
    [TestCase(SpellFamily.Generic, true, "player", false, Description = "a spell of creatures")]
    [TestCase(SpellFamily.DemonHunter, false, "player", false, Description = "it chose to cast it")]
    [TestCase(SpellFamily.DemonHunter, true, "creature", false, Description = "on itself")]
    public void WhatSpellsOfPlayersCauseIsNoDeedOfTheCreature(SpellFamily family, bool isTriggered, string target, bool isForPlayer)
    {
        const uint spell = 7;
        var spells = Substitute.For<IDbcSpellService>();
        spells.GetSpellFamily(spell).Returns(family);
        var deeds = new SeenDeeds();
        deeds.Add(new SniffEvent { Type = SniffEventType.SpellCast, Spell = spell, Guid = "creature", Target = target, Triggered = isTriggered ? true : null });
        Assert.That(deeds.CastsForPlayerClasses(spells).Any(), Is.EqualTo(isForPlayer));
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

    [TestCase(false, new uint[] { 8 })]
    [TestCase(true, new uint[0], Description = "nobody knows which one began")]
    public void OnlyTheFirstCastNeedsAScript(bool isMutual, uint[] ofOthers)
    {
        const uint first = 7, second = 8;
        var spells = Substitute.For<IDbcSpellService>();
        spells.Exists(Arg.Any<uint>()).Returns(true);
        spells.GetSpellEffectsCount(Arg.Any<uint>()).Returns(1);
        spells.GetSpellEffectTriggerSpell(first, 0).Returns(second);
        spells.GetSpellEffectTriggerSpell(second, 0).Returns(isMutual ? first : 0);
        var deeds = new SeenDeeds();
        deeds.Add(new SniffEvent { Type = SniffEventType.SpellCast, Spell = first });
        deeds.Add(new SniffEvent { Type = SniffEventType.SpellCast, Spell = second });
        Assert.That(deeds.CastsOfCasts(spells), Is.EqualTo(ofOthers));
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
