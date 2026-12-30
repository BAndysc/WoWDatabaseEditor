#nullable enable
using System.Threading.Tasks;
using NSubstitute;
using NUnit.Framework;
using WDE.Common.Database;
using WDE.Common.Services.MessageBox;
using WDE.QueryGenerators.Base;
using WDE.SmartScriptEditor.Data;
using WDE.SmartScriptEditor.Editor;
using WDE.SmartScriptEditor.Inspections.Database;
using WDE.SmartScriptEditor.Models;

namespace WDE.SmartScriptEditor.Test.Inspections;

public class QuestsInspectionTests
{
    private const int Accepted = 19, Rewarded = 20;
    private const uint Creature = 3287, OldQuest = 790, NewQuest = 25129, SeasonalQuest = 11408, Missing = 5;

    private IDatabaseProvider database = null!;
    private IQuestRelationProvider relations = null!;

    private sealed record Relation(uint Entry, uint Quest, QuestRelationObjectType Type = QuestRelationObjectType.Creature) : IQuestRelation;

    [SetUp]
    public void SetUp()
    {
        IQuestRelation[] enders = [new Relation(Creature, NewQuest), new Relation(Creature, OldQuest, QuestRelationObjectType.GameObject), new Relation(Creature + 1, OldQuest)];
        database = Substitute.For<IDatabaseProvider>();
        database.GetQuestStarters(default).ReturnsForAnyArgs([]);
        database.GetQuestEnders(NewQuest).Returns([enders[0]]);
        database.GetQuestEnders(OldQuest).Returns([enders[1], enders[2]]);
        database.GetQuestEnders(Missing).Returns([]);
        database.GetAllQuestEnders().Returns(enders);
        database.GetQuestTemplate(OldQuest).Returns(new AbstractQuestTemplate { Name = "Sarkoth" });
        database.GetQuestTemplate(NewQuest).Returns(new AbstractQuestTemplate { Name = "Sarkoth" });
        database.GetQuestTemplate(SeasonalQuest).Returns(new AbstractQuestTemplate { Name = "Bark" });
        database.GetQuestTemplate(Missing).Returns((IQuestTemplate?)null);
        relations = Substitute.For<IQuestRelationProvider>();
        relations.GetEventQuests().Returns([new GameEventQuest(24, SeasonalQuest, QuestRelationObjectType.Creature, Creature)]);
    }

    private static SmartScript ScriptWith(int id, uint quest, int entryOrGuid = (int)Creature, SmartScriptType type = SmartScriptType.Creature)
    {
        var features = Substitute.For<IEditorFeatures>();
        features.EventParametersCount.Returns(new ParametersCount(4, 0, 0));
        var item = Substitute.For<ISmartScriptSolutionItem>();
        item.EntryOrGuid.Returns(entryOrGuid);
        item.Entry.Returns((uint?)null);
        item.SmartType.Returns(type);
        var script = new SmartScript(item, Substitute.For<ISmartFactory>(), Substitute.For<ISmartDataManager>(), Substitute.For<IMessageBoxService>(), features, Substitute.For<ISmartScriptImporter>());
        var e = new SmartEvent(id, features);
        e.GetParameter(0).Value = quest;
        script.Events.Add(e);
        return script;
    }

    [TestCase(Rewarded, OldQuest, "\"Sarkoth\", but this creature does not take it back: the event will never happen. It takes back 25129 with the same title.")]
    [TestCase(Rewarded, NewQuest, null)]
    [TestCase(Rewarded, 0u, null, Description = "any quest")]
    [TestCase(Rewarded, Missing, "which does not exist")]
    [TestCase(Accepted, OldQuest, "does not give it")]
    [TestCase(Accepted, SeasonalQuest, null, Description = "it gives it only while the game event is active")]
    [TestCase(1, OldQuest, null, Description = "another event")]
    public async Task AnEventForTheQuestOfSomebodyElseNeverHappens(int id, uint quest, string? expected)
    {
        var problems = await new QuestsInspection(database, relations).Inspect(ScriptWith(id, quest));
        Assert.That(problems, Has.Count.EqualTo(expected == null ? 0 : 1));
        if (expected != null)
            Assert.That(problems[0].Message, Does.Contain(expected));
    }

    [Test]
    public async Task OnlyWhoIsKnownIsCompared()
    {
        var quests = new QuestsInspection(database, null);
        Assert.That(await quests.Inspect(ScriptWith(Rewarded, Missing, -100)), Is.Empty, "the entry of the spawn is not known");
        Assert.That(await quests.Inspect(ScriptWith(Rewarded, Missing, type: SmartScriptType.AreaTrigger)), Is.Empty);
        Assert.That(await quests.Inspect(ScriptWith(Rewarded, OldQuest, type: SmartScriptType.GameObject)), Is.Empty, "the gameobject ends it");
    }
}
