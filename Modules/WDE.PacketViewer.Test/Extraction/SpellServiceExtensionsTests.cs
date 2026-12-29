using NSubstitute;
using NUnit.Framework;
using WDE.Common.Services;
using WDE.PacketViewer.Extraction.Extractors;

namespace WDE.PacketViewer.Test.Extraction;

public class SpellServiceExtensionsTests
{
    private const uint Spell = 100;

    [TestCase(SpellTarget.UnitCaster, true)]
    [TestCase(SpellTarget.UnitMaster, true, Description = "whoever summoned it")]
    [TestCase(SpellTarget.UnitTargetAny, false)]
    [TestCase(SpellTarget.UnitTargetEnemy, false)]
    public void WhatASpellFindsAloneNoScriptHasToName(SpellTarget target, bool findsIt)
    {
        var spells = Substitute.For<IDbcSpellService>();
        spells.Exists(Spell).Returns(true);
        spells.GetSpellEffectsCount(Spell).Returns(1);
        spells.GetSpellEffectType(Spell, 0).Returns(SpellEffectType.Dummy);
        spells.GetSpellEffectTargetType(Spell, 0).Returns((target, SpellTarget.NoTarget));
        Assert.That(spells.IsAroundCaster(Spell), Is.EqualTo(findsIt));
    }
}
