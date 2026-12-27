using System.Linq;
using NUnit.Framework;
using WDE.PacketViewer.Mcp.SniffEvents;

namespace WDE.PacketViewer.Test.Extraction;

public class QuestSummaryTests
{
    [Test]
    public void SpellsCastAlsoOutsideOfTheQuestAreRoutine()
    {
        SniffEvent Event(int packet, uint spell, string guid = "p", SniffEventType type = SniffEventType.SpellCast) => new() { Packet = packet, Type = type, Guid = guid, Spell = spell };
        var events = new[]
            {
                Event(12, 4, type: SniffEventType.PlayerUseItem), Event(12, 1), Event(13, 2), Event(1, 2), Event(30, 3, "other"), Event(31, 3, "other"), Event(32, 3, "other")
            }
            .Concat(Enumerable.Range(20, 3).SelectMany(p => new[] { Event(p, 1), Event(p, 4) }));
        // 2 is cast once outside, 3 by another one, 4 is the spell of an item
        Assert.That(SniffQuestSummaryTool.RoutineCasts(events, "p", 10, 15), Is.EquivalentTo(new[] { 1u }));
    }
}
