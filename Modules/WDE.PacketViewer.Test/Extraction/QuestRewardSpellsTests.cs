using System.Collections.Generic;
using NUnit.Framework;
using WDE.PacketViewer.Extraction.Drafts;
using WDE.PacketViewer.Mcp.SniffEvents;
using WowPacketParser.Proto;

namespace WDE.PacketViewer.Test.Extraction;

public class QuestRewardSpellsTests
{
    private const string Giver = "giver", Player = "player";
    private const uint Quest = 5, Reward = 100, Other = 200;

    private static SniffEvent Cast(int packet, long time, uint spell, string target) => new() { Type = SniffEventType.SpellCast, Packet = packet, TimeMs = time, Guid = Giver, Spell = spell, Target = target };

    [Test]
    public void OnlyTheCastOnThePlayerInTheMomentOfTheReward()
    {
        var objects = new Dictionary<string, SniffObjectInfo>
        {
            [Player] = new() { Guid = Player, ObjectType = UniversalHighGuid.Player },
            [Giver] = new() { Guid = Giver, ObjectType = UniversalHighGuid.Creature }
        };
        SniffEvent[] events =
        [
            Cast(1, 0, Other, Player),
            Cast(2, 5000, Reward, Player),
            Cast(3, 5000, Other, Giver),
            new() { Type = SniffEventType.QuestReward, Packet = 4, TimeMs = 5030, Guid = Giver, Quest = Quest },
            Cast(5, 7000, Other, Player)
        ];

        Assert.That(QuestRewardSpells.Find(events, objects, 0, 10), Is.EqualTo(new[] { new QuestRewardSpell(Quest, Reward, 2) }));
        Assert.That(QuestRewardSpells.Find(events, objects, 3, 10), Is.Empty);
    }
}
