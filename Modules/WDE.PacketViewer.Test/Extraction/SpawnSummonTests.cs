using System.Linq;
using NUnit.Framework;
using WDE.PacketViewer.Extraction.Drafts;
using WDE.PacketViewer.Mcp.SniffEvents;
using WowPacketParser.Proto;

namespace WDE.PacketViewer.Test.Extraction;

public class SpawnSummonTests
{
    private const uint Captive = 38643, Shaman = 38644, Spell = 72243;

    private static SniffObjectInfo Creature(uint entry, float x, uint? spell = null) =>
        new() { Guid = $"{entry} {x}", ObjectType = UniversalHighGuid.Creature, Entry = entry, FirstPosition = [x, 0, 0], CreatedBySpell = spell };

    [TestCase(5, Spell, true)]
    [TestCase(80, Spell, false, Description = "they come somewhere else")]
    [TestCase(5, null, false, Description = "no spell makes them")]
    public void WhoStandsNextToItBringsIt(float yards, uint? spell, bool isFound)
    {
        var objects = Enumerable.Range(0, 4).Select(i => i * 1000f).SelectMany(x => new[] { Creature(Captive, x), Creature(Shaman, x + yards, spell) }).ToList();
        Assert.That(SpawnSummon.Find(objects, Captive, Shaman), Is.EqualTo(isFound ? new SpawnSummon(Shaman, Spell, 4, 4) : (SpawnSummon?)null));
    }
}
