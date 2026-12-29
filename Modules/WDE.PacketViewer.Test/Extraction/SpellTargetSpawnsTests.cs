using System.Linq;
using NSubstitute;
using NUnit.Framework;
using WDE.Common.Database;
using WDE.PacketViewer.Extraction;
using WDE.PacketViewer.Extraction.Combat;
using WDE.PacketViewer.Mcp.SniffEvents;
using WDE.QueryGenerators.Base;
using WowPacketParser.Proto;

namespace WDE.PacketViewer.Test.Extraction;

public class SpellTargetSpawnsTests
{
    private static readonly SpellTargetEntry Bunny = new(SpellTargetKind.Creature, 5);
    private readonly ICreature near = Spawn(1, 4), far = Spawn(2, 20), caster = Spawn(9, 0);

    private static ICreature Spawn(uint guid, float x)
    {
        var spawn = Substitute.For<ICreature>();
        spawn.Guid.Returns(guid);
        spawn.X.Returns(x);
        return spawn;
    }

    private static SniffedObject Unit(string guid, ICreature spawn) => new()
    {
        Guid = new UniversalGuid(), GuidString = guid, Map = 0, DatabaseCreature = spawn,
        Sightings = { new Sighting(0, new SniffObjectInfo { Guid = guid, FirstPosition = [spawn.X, 0, 0] }) }
    };

    private uint? Find(params string[] hit)
    {
        var units = new[] { Unit("caster", caster), Unit("near", near), Unit("far", far) }.ToDictionary(u => u.GuidString);
        return SpellTargetSpawns.Find(hit.Select(h => new SpellHit("caster", h, Bunny)), Bunny, units, [near, far]);
    }

    [Test]
    public void AFartherOneIsMeantItself() => Assert.That(Find("far"), Is.EqualTo(2));

    [Test]
    public void TheClosestOneNeedsOnlyTheEntry() => Assert.That(Find("near"), Is.Null);

    [Test]
    public void SeveralOnesAreOfTheEntry() => Assert.That(Find("far", "near"), Is.Null);
}
