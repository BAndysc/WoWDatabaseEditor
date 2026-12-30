using System.Linq;
using System.Numerics;
using NSubstitute;
using NUnit.Framework;
using WDE.Common.Services;
using WDE.PacketViewer.Extraction.Combat;
using WDE.PacketViewer.Mcp.SniffEvents;
using WDE.PacketViewer.Processing.Processors;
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

    [TestCase(100, 1.5f)]
    [TestCase(300, 0, Description = "something else took the player away")]
    public void TheTeleportTellsTheFacing(float x, float facing)
    {
        var sniff = SceneDoubtsTests.NewSniff();
        sniff.Events.AddRange([Cast(5, 100), new SniffEvent { Type = SniffEventType.PlayerTeleported, Packet = 6, TimeMs = 9, Map = OldMap, Position = [x, 0, 0], Orientation = 1.5f }]);
        Assert.That(SpellPlaceFinder.Find([sniff], Spells(SpellTarget.DestDb, SpellEffectType.TeleportUnits)).Single().Places.Single().Place.Orientation, Is.EqualTo(facing));
    }

    [Test]
    public void NobodySeesOnWhichMapAnotherPlayerComes()
    {
        var recorder = Substitute.For<IPlayerGuidFollower>();
        recorder.PlayerGuid.Returns(new UniversalGuid { Entry = 7, Type = UniversalHighGuid.Player });
        var sniff = SceneDoubtsTests.NewSniff(recorder);
        sniff.Events.AddRange([Cast(5, 100), Cast(6, 100), new SniffEvent { Type = SniffEventType.Spawn, Packet = 9, TimeMs = 9, Map = NewMap }]);
        var place = SpellPlaceFinder.Find([sniff], Spells(SpellTarget.DestDb, SpellEffectType.TeleportUnits)).Single().Places.Single();
        Assert.That((place.IsMapKnown, place.Times), Is.EqualTo((false, 2)));
        Assert.That(place.IsAt(place.Place with { Map = 571 }), Is.True, "it can be that one");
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
