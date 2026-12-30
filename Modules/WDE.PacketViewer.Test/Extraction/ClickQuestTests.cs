using NUnit.Framework;
using WDE.PacketViewer.Extraction;
using WDE.PacketViewer.Mcp.SniffEvents;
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
        Assert.That(ClickQuest.Find([events], Prideling), Is.EqualTo(quest));
    }

    [Test]
    public void WhoClicksItWithoutTheQuestNeedsNone()
    {
        SniffEvent[] with = [new() { TimeMs = 1000, Type = SniffEventType.QuestAccept, Quest = Quest }, Unlocked(1200)];
        SniffEvent[] without = [new() { TimeMs = 1000, Type = SniffEventType.PlayerSpellClick, Entry = Prideling }];
        Assert.That(ClickQuest.Find([with, without], Prideling), Is.Null);
    }

    private static SniffEvent Unlocked(long time) => new() { TimeMs = time, Type = SniffEventType.NpcFlagsChanged, Entry = Prideling, Id = (uint)NpcFlags.SpellClick, OldValue = 0 };
}
