using System.Linq;
using NSubstitute;
using NUnit.Framework;
using WDE.Common.Services;
using WDE.PacketViewer.Extraction.Combat;

namespace WDE.PacketViewer.Test.Extraction;

public class SpellTargetFinderTests
{
    private const uint Spell = 1;

    [TestCase(SpellTarget.UnitNearbyEntry, SpellTarget.NoTarget, true)]
    [TestCase(SpellTarget.SrcCaster, SpellTarget.UnitSrcAreaEntry, false)]
    public void TheEffectsWhichLookForAnEntryAreFound(SpellTarget a, SpellTarget b, bool isNearby)
    {
        var spells = Spells((SpellTarget.UnitCaster, SpellTarget.NoTarget), (a, b));
        Assert.That(SpellTargetSearch.Of(spells, Spell), Is.EqualTo(new SpellTargetSearch(2, isNearby, false)));
    }

    [Test]
    public void ASpellWithAChosenTargetLooksForNobody() => Assert.That(SpellTargetSearch.Of(Spells((SpellTarget.UnitTargetEnemy, SpellTarget.NoTarget)), Spell), Is.Null);

    [Test]
    public void OtherEffectsCanHitSomebodyElse() =>
        Assert.That(SpellTargetSearch.Of(Spells((SpellTarget.UnitTargetEnemy, SpellTarget.NoTarget), (SpellTarget.UnitNearbyEntry, SpellTarget.NoTarget)), Spell)?.HasOtherTargets, Is.True);

    private static IDbcSpellService Spells(params (SpellTarget, SpellTarget)[] effects)
    {
        var spells = Substitute.For<IDbcSpellService>();
        spells.Exists(Spell).Returns(true);
        spells.GetSpellEffectsCount(Spell).Returns(effects.Length);
        foreach (var (effect, index) in effects.Select((e, i) => (e, i)))
            spells.GetSpellEffectTargetType(Spell, index).Returns(effect);
        return spells;
    }
}
