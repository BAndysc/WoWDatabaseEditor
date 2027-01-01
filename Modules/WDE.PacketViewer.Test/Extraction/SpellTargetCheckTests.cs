using System.Threading.Tasks;
using NSubstitute;
using NUnit.Framework;
using WDE.Common.Database;
using WDE.Common.Services;
using WDE.PacketViewer.Extraction.Combat;
using WDE.PacketViewer.Extraction.Extractors;
using WDE.QueryGenerators.Base;

namespace WDE.PacketViewer.Test.Extraction;

public class SpellTargetCheckTests
{
    private const uint Periodic = 44366, Speed = 44365;

    [TestCase(SpellTarget.UnitSrcAreaEntry, false, 1)]
    [TestCase(SpellTarget.UnitSrcAreaEntry, true, 0, Description = "the database says whom it hits")]
    [TestCase(SpellTarget.UnitSrcAreaEnemy, false, 0, Description = "it needs no rows")]
    public async Task AnAuraWhoseSpellWouldHitEverybodyIsTold(SpellTarget target, bool hasRow, int notes)
    {
        var spells = Substitute.For<IDbcSpellService>();
        spells.Exists(Arg.Any<uint>()).Returns(true);
        spells.GetSpellEffectsCount(Arg.Any<uint>()).Returns(1);
        spells.GetSpellEffectTriggerSpell(Periodic, 0).Returns(Speed);
        spells.GetSpellAuraType(Periodic, 0).Returns(SpellAuraType.PeriodicTriggerSpell);
        spells.GetSpellEffectTargetType(Speed, 0).Returns((SpellTarget.SrcCaster, target));
        var database = Substitute.For<ICachedDatabaseProvider>();
        database.GetSpellScriptNames(Arg.Any<int>()).Returns([]);
        var targets = Substitute.For<ISpellTargetProvider>();
        targets.GetTargets(Speed).Returns(new KnownSpellTargets(hasRow ? [new SpellTargetEntry(SpellTargetKind.Creature, 1)] : [], false));
        Assert.That(await new SpellTargetCheck(database, spells, [targets]).NotesOfAuras([Periodic]), Has.Count.EqualTo(notes));
    }

    [TestCase(1644u, true, true)]
    [TestCase(1645u, true, false, Description = "it needs another object")]
    [TestCase(1644u, false, false, Description = "the core takes only what the rows say")]
    public async Task AnObjectWhichTheSpellNeedsNearbyIsItsTarget(uint focus, bool isTaken, bool needsNoRows)
    {
        const uint eggs = 56576, trap = 201972;
        var spells = Substitute.For<IDbcSpellService>();
        spells.GetSpellFocus(eggs).Returns(focus);
        var template = Substitute.For<IGameObjectTemplate>();
        template.Type.Returns(GameobjectType.SpellFocus);
        template[0].Returns(1644u);
        var database = Substitute.For<ICachedDatabaseProvider>();
        database.GetCachedGameObjectTemplate(trap).Returns(template);
        var targets = Substitute.For<ISpellTargetProvider>();
        targets.Supports(Arg.Any<SpellTargetKind>()).Returns(true);
        targets.TakesFocusObjects.Returns(isTaken);
        targets.GetTargets(eggs).Returns(new KnownSpellTargets([], false));
        var seen = new SeenSpellTargets { Spell = eggs, Search = new SpellTargetSearch(1, true, false), Hits = { [new SpellTargetEntry(SpellTargetKind.GameObject, trap)] = 7 } };
        Assert.That((await new SpellTargetCheck(database, spells, [targets]).Compare(seen))!.TakesFocus, Is.EqualTo(needsNoRows));
    }

    [TestCase("Glaive (5) looks for its targets by their entry", true)]
    [TestCase("Shot (6) looks for its targets by their entry", false)]
    public void NobodyHasToCheckWhatWasLookedUp(string lookedUp, bool expected) =>
        Assert.That(SpellTargetCheck.IsAnswered(SpellTargetCheck.AskForConditions("Glaive (5)", "whom it hits"), [lookedUp], ["Glaive (5)"]), Is.EqualTo(expected));
}
