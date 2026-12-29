using NSubstitute;
using NUnit.Framework;
using WDE.Common.Services;
using WDE.PacketViewer.Extraction.Extractors;

namespace WDE.PacketViewer.Test.Extraction;

public class PhasingAuraTests
{
    private const uint Spell = 76646;

    [TestCase(true, SpellAuraType.PhaseGroup)]
    [TestCase(true, SpellAuraType.Dummy, SpellAuraType.ModInvisibilityDetect)]
    [TestCase(false, SpellAuraType.Dummy)]
    [TestCase(false, SpellAuraType.ControlVehicle, SpellAuraType.PhaseGroup, Description = "it lasts as long as the ride")]
    public void AnAuraIsForAZoneUnlessItIsOfARide(bool isPhasing, params SpellAuraType[] auras)
    {
        var spells = Substitute.For<IDbcSpellService>();
        spells.Exists(Spell).Returns(true);
        spells.GetSpellEffectsCount(Spell).Returns(auras.Length);
        for (int i = 0; i < auras.Length; ++i)
            spells.GetSpellAuraType(Spell, i).Returns(auras[i]);
        Assert.That(spells.IsPhasing(Spell), Is.EqualTo(isPhasing));
    }
}
