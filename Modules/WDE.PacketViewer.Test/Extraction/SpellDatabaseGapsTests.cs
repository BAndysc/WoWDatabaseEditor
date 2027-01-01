using System.Collections.Generic;
using System.Threading.Tasks;
using NSubstitute;
using NUnit.Framework;
using WDE.Common.Services;
using WDE.QueryGenerators.Base;

namespace WDE.PacketViewer.Test.Extraction;

public class SpellDatabaseGapsTests
{
    private const uint Spell = 70473;

    [TestCase(SpellTarget.DestNearbyEntry, false, false, "Effect 1 looks for the closest creature")]
    [TestCase(SpellTarget.DestNearbyEntry, true, false, null)]
    [TestCase(SpellTarget.DestNearbyEntry, false, false, null, 1644u, Description = "it takes the object which it needs nearby")]
    [TestCase(SpellTarget.DestDb, true, false, "Effect 1 looks for a place")]
    [TestCase(SpellTarget.DestDb, false, true, null)]
    [TestCase(SpellTarget.UnitTargetEnemy, false, false, null)]
    public async Task WhatASpellNeedsFromTheDatabase(SpellTarget target, bool hasTarget, bool hasPlace, string? expected, uint? focus = null)
    {
        var spells = Substitute.For<IDbcSpellService>();
        spells.Exists(Spell).Returns(true);
        spells.GetSpellEffectsCount(Spell).Returns(2);
        spells.GetSpellEffectTargetType(Spell, 0).Returns((SpellTarget.UnitCaster, SpellTarget.NoTarget));
        spells.GetSpellEffectTargetType(Spell, 1).Returns((target, SpellTarget.NoTarget));
        spells.GetSpellFocus(Spell).Returns(focus);
        var targets = Substitute.For<ISpellTargetProvider>();
        targets.TakesFocusObjects.Returns(true);
        targets.GetTargets(Spell).Returns(new KnownSpellTargets(hasTarget ? [new SpellTargetEntry(SpellTargetKind.Creature, 5)] : [], false));
        var places = Substitute.For<ISpellPlaceProvider>();
        places.GetPlaces(Spell).Returns(hasPlace ? [new SpellPlace(1, default, 0)] : new List<SpellPlace>());

        var gaps = await new SpellDatabaseGaps(spells, [targets], [places]).Find(Spell);
        Assert.That(gaps, expected == null ? Is.Empty : Has.One.StartsWith(expected));
    }
}
