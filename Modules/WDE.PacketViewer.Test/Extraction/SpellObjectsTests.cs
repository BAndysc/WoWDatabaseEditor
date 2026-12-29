using System.Numerics;
using NSubstitute;
using NUnit.Framework;
using WDE.Common.Services;
using WDE.PacketViewer.Extraction;
using WDE.PacketViewer.Mcp.SniffEvents;
using WowPacketParser.Proto;

namespace WDE.PacketViewer.Test.Extraction;

public class SpellObjectsTests
{
    private const uint Explosion = 42532, Blaze = 191163;

    [TestCase(100, 0, true)]
    [TestCase(2000, 0, false, Description = "long after the cast")]
    [TestCase(100, 10, false, Description = "another place")]
    public void AnObjectWhichComesWithASpellIsItsOne(long after, float beside, bool isFound)
    {
        var sniff = SceneDoubtsTests.NewSniff();
        sniff.Objects[new UniversalGuid { Entry = Blaze }] = new SniffObjectInfo
            { Guid = "fire", Entry = Blaze, ObjectType = UniversalHighGuid.GameObject, Spawned = true, Map = 571, FirstPosition = [1, 2, 3] };
        sniff.Events.Add(new SniffEvent { Type = SniffEventType.SpellCast, Spell = Explosion, Guid = "trigger", Packet = 5 });
        sniff.Events.Add(new SniffEvent { Type = SniffEventType.Spawn, Guid = "fire", TimeMs = after });
        var spells = Substitute.For<IDbcSpellService>();
        spells.Exists(Explosion).Returns(true);
        spells.GetSpellEffectsCount(Explosion).Returns(1);
        spells.GetSpellEffectType(Explosion, 0).Returns(SpellEffectType.SummonObjectWild);
        spells.GetSpellEffectMiscValueA(Explosion, 0).Returns(Blaze);
        Assert.That(new SpellObjects([sniff], spells).At(Blaze, 571, new Vector3(1 + beside, 2, 3))?.Spell, Is.EqualTo(isFound ? Explosion : null));
    }
}
