using System.Linq;
using System.Numerics;
using NSubstitute;
using NUnit.Framework;
using WDE.Common.Services;
using WDE.PacketViewer.Extraction.Combat;
using WDE.PacketViewer.Mcp.SniffEvents;
using WowPacketParser.Proto;

namespace WDE.PacketViewer.Test.Extraction;

public class SpellPlaceFinderTests
{
    private const uint Spell = 1, Wagon = 9;
    private const int OldMap = 0, NewMap = 1;

    private static IDbcSpellService Spells(SpellTarget target, SpellEffectType effect = SpellEffectType.Summon)
    {
        var spells = Substitute.For<IDbcSpellService>();
        spells.Exists(Spell).Returns(true);
        spells.GetSpellEffectsCount(Spell).Returns(2);
        spells.GetSpellEffectTargetType(Spell, 1).Returns((target, SpellTarget.NoTarget));
        spells.GetSpellEffectType(Spell, 1).Returns(effect);
        return spells;
    }

    private static SniffEvent Cast(int packet, float x) => new() { Type = SniffEventType.SpellCast, Spell = Spell, Guid = "player", ObjectType = UniversalHighGuid.Player, Packet = packet, TimeMs = packet, Map = OldMap, Position = [x, 0, 0] };

    [Test]
    public void TheSummonedOneTellsTheFacing()
    {
        var sniff = SceneDoubtsTests.NewSniff();
        sniff.Events.Add(Cast(5, 100));
        sniff.Objects[new UniversalGuid { Entry = Wagon }] = new SniffObjectInfo
            { Guid = "wagon", Entry = Wagon, ObjectType = UniversalHighGuid.Vehicle, Spawned = true, CreatedBySpell = Spell, FirstPacket = 6, FirstPosition = [100, 0, 0.2f], FirstOrientation = 2 };
        var seen = SpellPlaceFinder.Find([sniff], Spells(SpellTarget.DestDb)).Single();
        Assert.That(seen.Effects, Is.EqualTo(new[] { 1 }));
        Assert.That(seen.Places.Single().Place, Is.EqualTo(new QueryGenerators.Base.SpellPlace(OldMap, new Vector3(100, 0, 0), 2)));
        Assert.That(seen.Actors, Is.EqualTo(new[] { Wagon }));
    }

    [Test]
    public void APlaceWhichIsChosenIsNoneOfTheDatabase()
    {
        var sniff = SceneDoubtsTests.NewSniff();
        sniff.Events.Add(Cast(5, 100));
        Assert.That(SpellPlaceFinder.Find([sniff], Spells(SpellTarget.DestDest)), Is.Empty);
    }

    [Test]
    public void TheMostSeenPlaceIsTheFirst()
    {
        var sniff = SceneDoubtsTests.NewSniff();
        sniff.Events.AddRange([Cast(5, 100), Cast(6, 200), Cast(7, 200.5f)]);
        Assert.That(SpellPlaceFinder.Find([sniff], Spells(SpellTarget.DestDb)).Single().Places.Select(p => (p.Place.Position.X, p.Times)), Is.EqualTo(new[] { (200f, 2), (100f, 1) }));
    }

    [TestCase(SpellEffectType.TeleportUnits, NewMap)]
    [TestCase(SpellEffectType.Summon, OldMap, Description = "the player went away for another reason")]
    public void ATeleportGoesToTheMapWhichComesNext(SpellEffectType effect, int map)
    {
        var sniff = SceneDoubtsTests.NewSniff();
        sniff.Events.AddRange([Cast(5, 100), new SniffEvent { Type = SniffEventType.Spawn, Packet = 9, TimeMs = 9, Map = NewMap }]);
        Assert.That(SpellPlaceFinder.Find([sniff], Spells(SpellTarget.DestDb, effect)).Single().Places.Single().Place.Map, Is.EqualTo(map));
    }
}
