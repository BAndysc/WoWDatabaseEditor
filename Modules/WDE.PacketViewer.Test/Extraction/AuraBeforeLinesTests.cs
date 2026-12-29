using NUnit.Framework;
using WDE.PacketViewer.Extraction.Extractors;
using WDE.PacketViewer.Mcp.SniffEvents;

namespace WDE.PacketViewer.Test.Extraction;

public class AuraBeforeLinesTests
{
    private const uint Aura = 128588;
    private static readonly long[] Lines = [10_000, 20_000];

    [TestCase(9_900, 19_900, 2)]
    [TestCase(9_900, 15_000, 1)]
    [TestCase(9_000, 19_900, 0, Description = "nothing before the first line")]
    [TestCase(10_100, 15_000, 0, Description = "after the line")]
    public void AuraRightBeforeTheLines(int begins, int ends, int lines)
    {
        SniffEvent[] events =
        [
            new() { Packet = 1, TimeMs = begins, Type = SniffEventType.AuraApplied, Guid = "p", Spell = Aura },
            new() { Packet = 2, TimeMs = ends, Type = SniffEventType.AuraRemoved, Guid = "p", Spell = Aura }
        ];
        Assert.That(AuraBeforeLines.Find(events, "p", Lines), Is.EqualTo(lines == 0 ? null : (AuraBeforeLines?)new AuraBeforeLines(Aura, lines, true)));
        Assert.That(AuraBeforeLines.Find(events, "other", Lines), Is.Null);
    }
}
