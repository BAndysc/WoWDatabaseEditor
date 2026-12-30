using NSubstitute;
using NUnit.Framework;
using WDE.Common.Services;
using WDE.PacketViewer.Extraction.Combat;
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

    [TestCase(SpellEffectType.TeleportUnits)]
    [TestCase(SpellEffectType.TeleportUnitsNew)]
    public void WhoAppearsBehindSomebodyNeedsThatOne(SpellEffectType teleport)
    {
        var spells = Substitute.For<IDbcSpellService>();
        spells.Exists(Spell).Returns(true);
        spells.GetSpellEffectsCount(Spell).Returns(1);
        spells.GetSpellEffectType(Spell, 0).Returns(teleport);
        spells.GetSpellEffectTargetType(Spell, 0).Returns((SpellTarget.UnitCaster, SpellTarget.DestTargetBack));
        Assert.That((spells.IsAroundCaster(Spell), spells.NeedsEnemy(Spell)), Is.EqualTo((false, true)));
    }

    [TestCase(SpellAuraType.PeriodicTriggerSpell, false)]
    [TestCase(SpellAuraType.ProcTriggerSpell, true, Description = "only after a hit")]
    public void WhatAnAuraCastsAgainAndAgainNeedsNoScript(SpellAuraType type, bool stays)
    {
        const uint aura = 200;
        var spells = Substitute.For<IDbcSpellService>();
        spells.Exists(aura).Returns(true);
        spells.GetSpellEffectsCount(aura).Returns(1);
        spells.GetSpellEffectTriggerSpell(aura, 0).Returns(Spell);
        spells.GetSpellAuraType(aura, 0).Returns(type);
        var record = new AmbientRecord { Entry = 1, Actions = { [AmbientKey.Of(Spell)] = new AmbientObservation() } };
        record.TakeOutCastsOf([aura], spells);
        Assert.That(record.Actions.ContainsKey(AmbientKey.Of(Spell)), Is.EqualTo(stays));
    }
}
