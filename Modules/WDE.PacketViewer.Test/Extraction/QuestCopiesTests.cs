using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using NSubstitute;
using NUnit.Framework;
using WDE.Common.Database;
using WDE.Common.Services.Mcp;
using WDE.PacketViewer.Extraction.Drafts;
using WDE.PacketViewer.Extraction.Drafts.Models;
using WDE.PacketViewer.Extraction.Verification;

namespace WDE.PacketViewer.Test.Extraction;

/// <summary>Vol'jin takes back one quest from each class.</summary>
public class QuestCopiesTests
{
    private const uint Chief = 38966, Other = 5, OfDruids = 24769, OfWarriors = 24643, ForAll = 24814, SameClass = 9, Elsewhere = 10;

    private static ICachedDatabaseProvider Database()
    {
        var database = Substitute.For<ICachedDatabaseProvider>();
        IReadOnlyList<IQuestRelation>? enders = [Relation(Chief, OfDruids), Relation(Chief, OfWarriors), Relation(Chief, ForAll), Relation(Chief, SameClass), Relation(Other, Elsewhere)];
        database.GetAllQuestEnders().Returns(enders);
        foreach (var (quest, title, classes) in new[]
                 {
                     (OfDruids, "More Than Expected", CharacterClasses.Druid), (OfWarriors, "More Than Expected", CharacterClasses.Warrior), (ForAll, "More Than Expected", CharacterClasses.None),
                     (SameClass, "More Than Expected", CharacterClasses.Druid), (Elsewhere, "More Than Expected", CharacterClasses.Mage)
                 })
        {
            var template = Substitute.For<IQuestTemplate>();
            template.Entry.Returns(quest);
            template.Name.Returns(title);
            template.AllowableClasses.Returns(classes);
            database.GetQuestTemplate(quest).Returns(template);
        }
        return database;
    }

    private static IQuestRelation Relation(uint creature, uint quest)
    {
        var relation = Substitute.For<IQuestRelation>();
        relation.Type.Returns(QuestRelationObjectType.Creature);
        relation.Entry.Returns(creature);
        relation.Quest.Returns(quest);
        return relation;
    }

    [TestCase(OfDruids, new[] { OfWarriors })]
    [TestCase(ForAll, new uint[0], Description = "everybody can have it")]
    [TestCase(Elsewhere, new uint[0], Description = "another creature")]
    public async Task OnlyTheOnesOfOtherPlayers(uint quest, uint[] copies) => Assert.That(await Database().CopiesOf(quest, true), Is.EqualTo(copies));

    [Test]
    public async Task EachCopyStartsTheScene()
    {
        List<SceneStep> steps =
        [
            new() { Kind = SceneStepKind.Emote, Entry = Chief, Actor = "chief", Time = 0, Id = 1 },
            new() { Kind = SceneStepKind.Emote, Entry = Chief, Actor = "chief", Time = 4000, Id = 5 }
        ];
        var trigger = new SceneTrigger { Kind = SceneTriggerKind.QuestReward, Id = OfDruids, Entry = Chief, TimeMs = 0, Description = "" };
        var drafts = await new SmartScriptDraftWriter(Database(), new NoMcpToolCaller(), new WrathSmartScriptDialect()).Scene(Chief, steps, null, trigger, []);
        var scripts = drafts.Select(d => d.Arguments).OfType<SmartScriptDraft>().ToList();

        var list = scripts.Single(s => s.ScriptType == SmartScriptType.TimedActionList);
        Assert.That(list.EntryOrGuid, Is.EqualTo(Chief * 100));
        Assert.That(list.Script.Events.Select(e => (e.Params[0], e.Actions!.Single().Params[0])), Is.EqualTo(new[] { (0L, 1L), (4000L, 5L) }));
        var events = scripts.Single(s => s.ScriptType == SmartScriptType.Creature).Script.Events;
        Assert.That(events.Select(e => (e.Id, e.Params[0])), Is.EqualTo(new[] { (SmartEventType.RewardQuest, (long)OfDruids), (SmartEventType.RewardQuest, (long)OfWarriors) }));
        Assert.That(events.SelectMany(e => e.Actions!).Select(a => (a.Id, a.Params[0])), Is.All.EqualTo((SmartActionType.CallTimedActionList, list.EntryOrGuid)));
    }
}
