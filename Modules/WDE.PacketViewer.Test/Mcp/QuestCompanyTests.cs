using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using WDE.Common.Database;
using WDE.PacketViewer.Mcp.SniffEvents;
using WDE.PacketViewer.Test.Extraction;
using WowPacketParser.Proto;

namespace WDE.PacketViewer.Test.Mcp;

[FixtureLifeCycle(LifeCycle.InstancePerTestCase)]
public class QuestCompanyTests
{
    private const uint Quest = 7, Giver = 1, Raider = 2, Worg = 3, Guard = 4, Thief = 5;
    private const int Stolen = 100;

    private readonly SniffEventCollector sniff = SceneDoubtsTests.NewSniff();
    private readonly List<SniffEvent> window = [];

    private void Add(SniffEventType type, uint entry, bool inWindow = true, string? text = null, uint? quest = null)
    {
        var e = new SniffEvent { Packet = sniff.Events.Count + 1, Type = type, Entry = entry, Guid = $"{entry}", ObjectType = UniversalHighGuid.Creature, Text = text, Quest = quest };
        sniff.Events.Add(e);
        if (inWindow)
            window.Add(e);
    }

    private static ICreatureTemplate TemplateOf(uint entry) => new AbstractCreatureTemplate { Entry = entry, KillCredit1 = entry == Worg ? Raider : 0 };

    private QuestCompany Find(params IQuestObjective[] objectives) => QuestCompany.Find(sniff, window, Quest, objectives, TemplateOf);

    private bool IsBystander(QuestCompany company, uint entry) => company.IsBystander(UniversalHighGuid.Creature, entry, window.Where(e => e.Entry == entry));

    [Test]
    public void WhoLivesThereIsNotOfTheQuest()
    {
        foreach (var entry in new[] { Giver, Raider, Worg, Guard, Thief })
            Add(SniffEventType.SpellCast, entry, inWindow: false);
        Add(SniffEventType.QuestAccept, Giver, quest: Quest);
        foreach (var entry in new[] { Raider, Worg, Guard, Thief })
            Add(SniffEventType.SpellCast, entry);
        sniff.Loots.Add(new SniffedLoot(3, 0, Thief, false, "5", "", 0, 0, [new SniffedLootItem(Stolen, false, 1, 0)]));

        var company = Find(QuestRequirements.ToObjectives(Quest, [new RequiredObject((int)Raider, 12, "")], [new RequiredItem(Stolen, 1), default]).ToArray());
        Assert.That(new[] { Giver, Raider, Worg, Guard, Thief }.Where(entry => IsBystander(company, entry)), Is.EqualTo(new[] { Guard }));
    }

    [TestCase(false, "Watch out!", false, Description = "it came for the quest")]
    [TestCase(true, "Watch out!", false, Description = "it says something new")]
    [TestCase(true, "Hello.", true)]
    public void WhoDoesSomethingNewIsShown(bool wasThere, string text, bool isBystander)
    {
        if (wasThere)
            Add(SniffEventType.Chat, Guard, inWindow: false, text: "Hello.");
        Add(SniffEventType.QuestAccept, Giver, quest: Quest);
        Add(SniffEventType.Chat, Guard, text: text);
        Assert.That(IsBystander(Find(), Guard), Is.EqualTo(isBystander));
    }

    [Test]
    public void ObjectivesOfColumnsKeepTheirPlaces()
    {
        var objectives = QuestRequirements.ToObjectives(Quest, [default, new RequiredObject(-50, 3, "Barrels burnt")], [default, default, new RequiredItem(60, 2)]);
        Assert.That(objectives.Select(o => (o.Type, o.StorageIndex, o.ObjectId, o.Amount, o.Description)),
            Is.EqualTo(new[] { (QuestObjectiveType.GameObject, 1, 50, 3, "Barrels burnt"), (QuestObjectiveType.Item, 2, 60, 2, (string?)null) }));
    }
}
