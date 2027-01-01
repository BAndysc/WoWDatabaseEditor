using System.Collections.Generic;
using NUnit.Framework;
using WDE.PacketViewer.Extraction.Extractors;
using WDE.PacketViewer.Mcp.SniffEvents;
using WowPacketParser.Proto;

namespace WDE.PacketViewer.Test.Extraction;

public class FightTimesTests
{
    private const string Servant = "servant";

    /// <summary>The client is told of the control only after the first line. (28802 of quest 12686)</summary>
    [TestCase(false, 5500, true, Description = "it speaks in its fight")]
    [TestCase(false, 8000, true, Description = "and right after it")]
    [TestCase(true, 3000, true)]
    [TestCase(true, 5500, false)]
    [TestCase(true, 8000, false)]
    public void TheFightIsOverWhenThePlayerCharmsIt(bool isCharmed, long line, bool isOfFight)
    {
        List<SniffEvent> events =
        [
            new() { Type = SniffEventType.CombatEnter, Guid = Servant, TimeMs = 1000 },
            new() { Type = SniffEventType.CombatExit, Guid = Servant, TimeMs = 6000 }
        ];
        var info = new SniffObjectInfo { Guid = Servant, Entry = 28802, ObjectType = UniversalHighGuid.Creature, FirstPacket = 1, LastPacket = 9 };
        if (isCharmed)
            info.Controlled.Add(new ControlledTime(6000, null));

        Assert.That(new FightTimes(events, [info]).Has(Servant, line), Is.EqualTo(isOfFight));
    }
}
