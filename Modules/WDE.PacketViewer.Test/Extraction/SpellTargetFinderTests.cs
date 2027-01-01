using System.Linq;
using NSubstitute;
using NUnit.Framework;
using WDE.Common.Services;
using WDE.PacketViewer.Extraction.Combat;
using WDE.PacketViewer.Extraction.Extractors;
using WDE.PacketViewer.Mcp.SniffEvents;
using WowPacketParser.Proto;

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

    [TestCase(5, true)]
    [TestCase(30, false, Description = "too far away for the spell")]
    public void WhoWasLeftOutCloserTells(float other, bool isOnlySome)
    {
        var sniff = SceneDoubtsTests.NewSniff();
        Stands("caster", 1, 0);
        Stands("hit", 2, 10);
        Stands("other", 2, other);
        Stands("summoned", 3, 50, Spell);
        sniff.Events.Add(new SniffEvent { Type = SniffEventType.SpellCast, Spell = Spell, Guid = "caster", ObjectType = UniversalHighGuid.Creature, Packet = 5, Targets = ["hit"] });
        var seen = SpellTargetFinder.Find([sniff], Spells((SpellTarget.SrcCaster, SpellTarget.UnitSrcAreaEntry))).Single();
        Assert.That(seen.OnlySome, Has.Count.EqualTo(isOnlySome ? 1 : 0));
        Assert.That(seen.Units, Is.EquivalentTo(new[] { "caster", "hit", "summoned" }));

        void Stands(string guid, uint entry, float x, uint? bySpell = null) => sniff.Objects[new UniversalGuid { Entry = (uint)sniff.Objects.Count }] = new SniffObjectInfo
            { Guid = guid, Entry = entry, ObjectType = UniversalHighGuid.Creature, Map = 0, FirstPosition = [x, 0, 0], LastPacket = 100, Spawned = bySpell != null, CreatedBySpell = bySpell };
    }

    [Test]
    public void WhoTheClientNeverSawIsATargetAsWell()
    {
        var sniff = SceneDoubtsTests.NewSniff();
        sniff.Events.Add(new SniffEvent { Type = SniffEventType.SpellCast, Spell = Spell, Guid = "caster", Targets = ["hidden"] });
        sniff.HitOutOfSight["hidden"] = new UniversalGuid { Entry = 26270, Type = UniversalHighGuid.Creature };
        var seen = SpellTargetFinder.Find([sniff], Spells((SpellTarget.SrcCaster, SpellTarget.UnitSrcAreaEntry))).Single();
        Assert.That(seen.Hits.Keys.Single().Entry, Is.EqualTo(26270));
    }

    [TestCase(1.5f, 0, 1, Description = "it stands somewhere else")]
    [TestCase(0.5f, 0, 0, Description = "it is the target")]
    [TestCase(0, -1.5f, 0, Description = "the spell goes to the middle of a big thing")]
    [TestCase(0, -20, 1, Description = "it is on another floor")]
    public void ASpellCanGoToSomebodyWhomPlayersCantSee(float away, float z, int emptyPlaces)
    {
        var sniff = SceneDoubtsTests.NewSniff();
        sniff.Objects[new UniversalGuid { Entry = 1 }] = new SniffObjectInfo { Guid = "other", Entry = 7, ObjectType = UniversalHighGuid.Creature, Map = 648, FirstPosition = [10 + away, 0, z], LastPacket = 100 };
        foreach (var packet in new[] { 5, 50 })
            sniff.Events.Add(new SniffEvent { Type = SniffEventType.SpellCast, Spell = Spell, Guid = "player", Packet = packet, Map = 648, Targets = ["player"], Position = [10, 0, 0] });
        var seen = SpellTargetFinder.Find([sniff], Spells((SpellTarget.DestNearbyEntry, SpellTarget.NoTarget))).Single();
        Assert.That((seen.EmptyPlaces.Count, seen.Hits.Count), Is.EqualTo((emptyPlaces, 1 - emptyPlaces)));
    }

    [TestCase(SpellTarget.DestDestRandom, 13, true)]
    [TestCase(SpellTarget.DestDestRandom, 200, false, Description = "its target moves")]
    [TestCase(SpellTarget.NoTarget, 13, false, Description = "it always goes to the target itself")]
    public void ASpellCanGoToRandomPointsAroundSomebody(SpellTarget b, float yards, bool isAround)
    {
        var sniff = SceneDoubtsTests.NewSniff();
        foreach (var x in new[] { 0, yards })
            sniff.Events.Add(new SniffEvent { Type = SniffEventType.SpellCast, Spell = Spell, Guid = "player", Packet = 5, Map = 648, Position = [x, 0, 0] });
        var place = UnseenSpellTargets.PlaceOf(SpellTargetFinder.Find([sniff], Spells((SpellTarget.DestNearbyEntry, b))).Single());
        Assert.That(place?.Position.X, Is.EqualTo(isAround ? yards / 2 : (float?)null));
    }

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
