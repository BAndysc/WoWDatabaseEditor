using System.Linq;
using NUnit.Framework;
using WDE.Common.Database;
using WDE.PacketViewer.Extraction;
using WDE.PacketViewer.Mcp.SniffEvents;
using WDE.QueryGenerators.Base;
using static WDE.Common.Database.GameDefines;

namespace WDE.PacketViewer.Test.Extraction;

public class ClickQuestTests
{
    private const uint Prideling = 47481, Quest = 28086;

    [TestCase(300, Quest)]
    [TestCase(9000, null, Description = "a script unlocks it")]
    public void ItCanBeClickedOnlyOnTheQuest(int afterMs, uint? quest)
    {
        SniffEvent[] events = [new() { TimeMs = 1000, Type = SniffEventType.QuestAccept, Quest = Quest }, Unlocked(1000 + afterMs)];
        Assert.That(ClickQuest.Find([events], Prideling)?.Quest, Is.EqualTo(quest));
    }

    /// <summary>The flag goes with the click and comes again after the ride. At the end it goes when the objectives are done, or only with the reward.</summary>
    [TestCase(20_100, QuestStates.Incomplete)]
    [TestCase(30_200, QuestStates.Taken)]
    public void TheFlagTellsHowLongItCanBeClicked(int lockedAt, QuestStates states)
    {
        SniffEvent[] events =
        [
            new() { TimeMs = 1000, Type = SniffEventType.QuestAccept, Quest = Quest }, Unlocked(2600), new() { TimeMs = 5000, Type = SniffEventType.PlayerSpellClick, Entry = Prideling }, Locked(5000), Unlocked(9000),
            new() { TimeMs = 20_000, Type = SniffEventType.QuestObjectivesComplete, Quest = Quest }, .. lockedAt < 30_000 ? [Locked(lockedAt)] : new SniffEvent[0],
            new() { TimeMs = 30_000, Type = SniffEventType.QuestReward, Quest = Quest }, .. lockedAt > 30_000 ? [Locked(lockedAt)] : new SniffEvent[0]
        ];
        Assert.That(ClickQuest.Find([events], Prideling), Is.EqualTo(new NeededQuest(Quest, states)));
    }

    [Test]
    public void WhoClicksItWithoutTheQuestNeedsNone()
    {
        SniffEvent[] with = [new() { TimeMs = 1000, Type = SniffEventType.QuestAccept, Quest = Quest }, Unlocked(1200)];
        SniffEvent[] without = [new() { TimeMs = 1000, Type = SniffEventType.PlayerSpellClick, Entry = Prideling }];
        Assert.That(ClickQuest.Find([with, without], Prideling), Is.Null);
    }

    [Test]
    public void EachQuestCanHaveItsOwnSpell()
    {
        const uint practice = 24502, match = 24503, matchAgain = 28414, trains = 70015, plays = 70075;
        SniffEvent[] events = [Taken(1, practice), Clicked(2), Clicked(3), Over(4, practice), Taken(5, match), Clicked(6), Taken(7, matchAgain), Clicked(8)];
        var found = ClickQuest.FindSpells([events], [Click(2, trains), Click(3, trains), Click(6, plays), Click(8, plays)]);
        Assert.That(found.Select(f => (f.Spell, string.Join(" ", f.WhileOnQuests))), Is.EqualTo(new[] { (trains, "24502"), (plays, "24503 28414") }));

        Assert.That(ClickQuest.FindSpells([events], [Click(2, trains), Click(3, plays)]), Is.Empty, "both on the same quest");
        Assert.That(ClickQuest.FindSpells([events], [Click(2, trains), Click(3, trains)]), Is.Empty, "it is one spell");

        static SniffEvent Taken(int packet, uint quest) => new() { Packet = packet, Type = SniffEventType.QuestAccept, Quest = quest };
        static SniffEvent Over(int packet, uint quest) => new() { Packet = packet, Type = SniffEventType.QuestReward, Quest = quest };
        static SniffEvent Clicked(int packet) => new() { Packet = packet, Type = SniffEventType.PlayerSpellClick, Entry = Prideling, Guid = "vehicle" };
        static SpellClicks.Click Click(int packet, uint spell) => new(packet, Prideling, "vehicle", spell, NpcSpellClickFlags.CasterClicker, false);
    }

    private static SniffEvent Locked(long time) => new() { TimeMs = time, Type = SniffEventType.NpcFlagsChanged, Entry = Prideling, Id = 0, OldValue = (uint)NpcFlags.SpellClick };
    private static SniffEvent Unlocked(long time) => new() { TimeMs = time, Type = SniffEventType.NpcFlagsChanged, Entry = Prideling, Id = (uint)NpcFlags.SpellClick, OldValue = 0 };
}
