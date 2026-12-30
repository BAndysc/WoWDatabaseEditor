using System.Linq;
using NUnit.Framework;
using WDE.PacketViewer.Extraction;
using WDE.PacketViewer.Extraction.Extractors;
using WDE.PacketViewer.Mcp.SniffEvents;
using WDE.QueryGenerators.Base;
using WowPacketParser.Proto;

namespace WDE.PacketViewer.Test.Extraction;

public class CreatureMoveExtractorTests
{
    private const uint Entry = 5;

    private static SniffedObject Unit(bool flies, bool isRooted, int moves) => new()
    {
        Guid = new UniversalGuid { Entry = Entry, Type = UniversalHighGuid.Creature }, GuidString = "a", Map = 0, Moves = moves,
        Sightings = { new Sighting(0, new SniffObjectInfo { MoveState = new SniffMoveState(flies, isRooted) }) }
    };

    [TestCase(4, 0, 0, true, true)]
    [TestCase(4, 1, 0, true, true, Description = "one of many is on the ground")]
    [TestCase(4, 4, 0, false, false, Description = "a script lets some of them fly")]
    [TestCase(4, 0, 1, true, false, Description = "what moves isn't rooted")]
    public void NearlyAllHaveToDoIt(int floating, int others, int moves, bool flies, bool isRooted)
    {
        var units = Enumerable.Range(0, floating).Select(_ => Unit(true, true, moves)).Concat(Enumerable.Range(0, others).Select(_ => Unit(false, false, 0)));
        Assert.That(CreatureMoveExtractor.StateOf(Entry, [.. units]), Is.EqualTo(new CreatureMoveState(Entry, flies, isRooted)));
    }
}
