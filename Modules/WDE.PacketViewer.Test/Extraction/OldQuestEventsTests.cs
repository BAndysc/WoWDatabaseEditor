using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using NSubstitute;
using NUnit.Framework;
using WDE.Common.Database;
using WDE.PacketViewer.Extraction.Drafts;
using WDE.PacketViewer.Extraction.Drafts.Models;
using WDE.PacketViewer.Mcp.SniffEvents;
using WowPacketParser.Proto;

namespace WDE.PacketViewer.Test.Extraction;

public class OldQuestEventsTests
{
    private const uint Npc = 3287, OldQuest = 790, NewQuest = 25129, NextQuest = 25130;

    private static ICachedDatabaseProvider Database(params (SmartEventType Type, uint Quest)[] waits)
    {
        var database = Substitute.For<ICachedDatabaseProvider>();
        // (made first: a substitute can't be set up inside the one of another)
        IReadOnlyList<IQuestRelation>? starters = Relations(NewQuest, NextQuest), enders = Relations(NewQuest);
        database.GetAllQuestStarters().Returns(starters);
        database.GetAllQuestEnders().Returns(enders);
        foreach (var (quest, title) in new[] { (OldQuest, "Sarkoth"), (NewQuest, "Sarkoth"), (NextQuest, "Back to the Den") })
        {
            var template = Substitute.For<IQuestTemplate>();
            template.Name.Returns(title);
            database.GetQuestTemplate(quest).Returns(template);
        }
        IReadOnlyList<ISmartScriptLine> lines = [.. waits.Select(w =>
        {
            var line = Substitute.For<ISmartScriptLine>();
            line.EventType.Returns((int)w.Type);
            line.EventParam1.Returns((int)w.Quest);
            return line;
        })];
        database.GetScriptForAsync(Npc, (int)Npc, SmartScriptType.Creature).Returns(lines);
        return database;
    }

    private static IReadOnlyList<IQuestRelation> Relations(params uint[] quests) => [.. quests.Select(quest =>
    {
        var relation = Substitute.For<IQuestRelation>();
        relation.Type.Returns(QuestRelationObjectType.Creature);
        relation.Entry.Returns(Npc);
        relation.Quest.Returns(quest);
        return relation;
    })];

    private static async Task<IReadOnlyList<OldQuestEvent>> Find(params (SmartEventType Type, uint Quest)[] waits) => await (await OldQuestEvents.Load(Database(waits)))!.Of(Npc);

    [Test]
    public async Task TheNewQuestHasTheSameTitle() =>
        Assert.That(await Find((SmartEventType.RewardQuest, OldQuest), (SmartEventType.Respawn, 5)), Is.EqualTo(new[] { new OldQuestEvent(SmartEventType.RewardQuest, OldQuest, "Sarkoth", NewQuest) }));

    [Test]
    public async Task TheNewQuestHasItsOwnEvent() =>
        Assert.That((await Find((SmartEventType.RewardQuest, OldQuest), (SmartEventType.RewardQuest, NewQuest))).Single().NewQuest, Is.Null);

    [Test]
    public async Task QuestsOfTheCreatureAreRight() =>
        Assert.That(await Find((SmartEventType.RewardQuest, NewQuest), (SmartEventType.AcceptedQuest, NextQuest), (SmartEventType.AcceptedQuest, 0)), Is.Empty);

    [Test]
    public async Task WaitsForAnyQuest()
    {
        var quests = (await OldQuestEvents.Load(Database((SmartEventType.AcceptedQuest, 0), (SmartEventType.RewardQuest, OldQuest))))!;
        Assert.That(await quests.WaitsFor(Npc, SmartEventType.AcceptedQuest, NextQuest), Is.True);
        Assert.That(await quests.WaitsFor(Npc, SmartEventType.RewardQuest, NewQuest), Is.False);
    }

    private static SniffEvent Quest(long time, SniffEventType type, uint quest) =>
        new() { Packet = (int)time, TimeMs = time, Type = type, Quest = quest, Guid = "npc", Entry = Npc, ObjectType = UniversalHighGuid.Creature };

    private static SceneStep Step(long time, SceneStepKind kind) => new() { Kind = kind, Entry = Npc, Actor = "npc", Time = time, Id = 8 };

    [TestCase(200, SceneStepKind.StandState, true)]
    [TestCase(3000, SceneStepKind.StandState, false, Description = "too late for an answer")]
    [TestCase(200, SceneStepKind.Talk, false)]
    public void TheStepBeforeTheSceneAnswersTheEarlierQuest(int delay, SceneStepKind kind, bool isAnswer)
    {
        const long start = 10_000;
        var earlier = EarlierAnswer.Find([Quest(start - delay, SniffEventType.QuestReward, NewQuest), Quest(start + 3600, SniffEventType.QuestAccept, NextQuest)], "npc", start, [Step(0, kind)]);
        Assert.That((earlier?.Trigger.Kind, earlier?.Trigger.Id, earlier?.Trigger.DelayMs), Is.EqualTo(isAnswer ? (SceneTriggerKind.QuestReward, NewQuest, (long)delay) : default((SceneTriggerKind?, uint?, long?))));
    }
}
