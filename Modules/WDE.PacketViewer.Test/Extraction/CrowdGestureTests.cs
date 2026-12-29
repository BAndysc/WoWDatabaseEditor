using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using WDE.PacketViewer.Extraction;
using WDE.PacketViewer.Mcp.SniffEvents;
using WowPacketParser.Proto;

namespace WDE.PacketViewer.Test.Extraction;

public class CrowdGestureTests
{
    private const uint Speaker = 1, Grunt = 2;
    private const int Salute = 66;

    private static SniffEvent Line(uint entry, long time) => new() { Type = SniffEventType.Chat, Entry = entry, Guid = "speaker", TimeMs = time, Text = "Grunts, ATTENTION!", ObjectType = UniversalHighGuid.Creature };

    private static IEnumerable<SniffEvent> Salutes(int units, long time) => Enumerable.Range(0, units)
        .Select(i => new SniffEvent { Type = SniffEventType.Emote, Emote = Salute, Entry = Grunt, Guid = $"grunt {i}", TimeMs = time + i, ObjectType = UniversalHighGuid.Creature });

    [TestCase(8, 2400, 8)]
    [TestCase(3, 2400, null, Description = "too few to be a crowd")]
    [TestCase(8, 9000, null, Description = "long after the line")]
    public void ACrowdAnswersALine(int units, int delay, int? found) =>
        Assert.That(CrowdGesture.Find([[Line(Speaker, 0), .. Salutes(units, delay)]], Grunt)?.Units, Is.EqualTo(found));

    [Test]
    public void ACrowdWithOneTimerAnswersNobody() =>
        Assert.That(CrowdGesture.Find([[Line(Speaker, 0), .. Salutes(8, 2000), .. Salutes(8, 20000), .. Salutes(8, 40000)]], Grunt), Is.Null);

    [Test]
    public void TheirOwnLineIsNoSignal() => Assert.That(CrowdGesture.Find([[Line(Grunt, 0), .. Salutes(8, 2400)]], Grunt), Is.Null);
}
