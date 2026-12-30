using System.Collections.Generic;
using NUnit.Framework;
using WDE.PacketViewer.Extraction.Extractors;
using WDE.PacketViewer.Mcp.SniffEvents;
using WowPacketParser.Proto;

namespace WDE.PacketViewer.Test.Extraction;

public class QuestGiverExtractorTests
{
    [Test]
    public void StartersAndEndersWithAllTheirPackets()
    {
        SniffEvent Event(int packet, SniffEventType type, UniversalHighGuid? objectType, uint? entry) => new() { Packet = packet, Type = type, ObjectType = objectType, Entry = entry, Quest = 7 };
        var found = QuestGiverExtractor.Find(new IReadOnlyList<SniffEvent>[]
        {
            new[] { Event(1, SniffEventType.QuestAccept, UniversalHighGuid.Creature, 5), Event(2, SniffEventType.QuestAccept, UniversalHighGuid.Creature, 5), Event(3, SniffEventType.QuestReward, UniversalHighGuid.GameObject, 6) },
            // from an item, and a quest which completes itself
            new[] { Event(4, SniffEventType.QuestAccept, UniversalHighGuid.Item, 9), Event(5, SniffEventType.QuestReward, null, null) },
            // only the windows, and a quest shared by a player
            new[] { Event(6, SniffEventType.QuestOfferReward, UniversalHighGuid.Creature, 8), Event(7, SniffEventType.QuestDetails, UniversalHighGuid.Creature, 5), Event(8, SniffEventType.QuestDetails, UniversalHighGuid.Player, 0) }
        });
        Assert.That(found.Keys, Is.EquivalentTo(new[] { new QuestGiverExtractor.Relation(true, false, 5, 7), new QuestGiverExtractor.Relation(false, true, 6, 7), new QuestGiverExtractor.Relation(false, false, 8, 7) }));
        Assert.That(found[new QuestGiverExtractor.Relation(true, false, 5, 7)], Is.EqualTo(new[] { 1, 2, 7 }));
    }

    [Test]
    public void WhoTheServerNamesNeedsNoVisit()
    {
        var seen = new Dictionary<QuestGiverExtractor.Relation, List<int>> { [new QuestGiverExtractor.Relation(false, false, 5, 7)] = [3] };
        NamedQuestEnder[] enders = [new(1, 7, 5, false), new(1, 7, 6, true), new(1, 8, 5, false), new(9, 8, 5, false)];
        var named = QuestGiverExtractor.FindNamed(enders, seen);
        Assert.That(named.Keys, Is.EquivalentTo(new[] { new QuestGiverExtractor.Relation(false, true, 6, 7), new QuestGiverExtractor.Relation(false, false, 5, 8) }));
        Assert.That(named[new QuestGiverExtractor.Relation(false, false, 5, 8)], Is.EqualTo(new[] { 1, 9 }));
    }
}
