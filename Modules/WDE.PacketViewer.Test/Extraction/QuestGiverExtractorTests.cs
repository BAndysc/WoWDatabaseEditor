using System.Collections.Generic;
using NUnit.Framework;
using WDE.PacketViewer.Extraction.Extractors;
using WDE.PacketViewer.Mcp.SniffEvents;

namespace WDE.PacketViewer.Test.Extraction;

public class QuestGiverExtractorTests
{
    [Test]
    public void StartersAndEndersWithAllTheirPackets()
    {
        SniffEvent Event(int packet, string type, string? objectType, uint? entry) => new() { Packet = packet, Type = type, ObjectType = objectType, Entry = entry, Quest = 7 };
        var found = QuestGiverExtractor.Find(new IReadOnlyList<SniffEvent>[]
        {
            new[] { Event(1, "quest_accept", "Creature", 5), Event(2, "quest_accept", "Creature", 5), Event(3, "quest_reward", "GameObject", 6) },
            // from an item, and a quest which completes itself
            new[] { Event(4, "quest_accept", "Item", 9), Event(5, "quest_reward", null, null) },
            // only the windows, and a quest shared by a player
            new[] { Event(6, "quest_offer_reward", "Creature", 8), Event(7, "quest_details", "Creature", 5), Event(8, "quest_details", "Player", 0) }
        });
        Assert.That(found.Keys, Is.EquivalentTo(new[] { new QuestGiverExtractor.Relation(true, false, 5, 7), new QuestGiverExtractor.Relation(false, true, 6, 7), new QuestGiverExtractor.Relation(false, false, 8, 7) }));
        Assert.That(found[new QuestGiverExtractor.Relation(true, false, 5, 7)], Is.EqualTo(new[] { 1, 2, 7 }));
    }
}
