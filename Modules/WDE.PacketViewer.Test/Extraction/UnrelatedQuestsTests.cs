using System.Collections.Generic;
using System.Threading.Tasks;
using NSubstitute;
using NUnit.Framework;
using WDE.Common.Database;
using WDE.PacketViewer.Extraction.Drafts.Models;
using WDE.PacketViewer.Extraction.Verification;

namespace WDE.PacketViewer.Test.Extraction;

public class UnrelatedQuestsTests
{
    private const uint Creature = 3287;
    private const uint Given = 25130;
    private const uint Old = 790;

    private static SmartEvent Of(SmartEventType id, uint quest) => new() { Id = id, Params = ScriptParameters.Create([quest]) };

    private static Task<IReadOnlyList<string>> NotesOf(QuestRelationObjectType type, params SmartEvent[] events)
    {
        var relation = Substitute.For<IQuestRelation>();
        relation.Entry.Returns(Creature);
        relation.Quest.Returns(Given);
        relation.Type.Returns(type);
        var database = Substitute.For<IDatabaseProvider>();
        database.GetQuestStarters(Arg.Any<uint>()).Returns([]);
        database.GetQuestEnders(Arg.Any<uint>()).Returns([]);
        database.GetQuestStarters(Given).Returns([relation]);
        return UnrelatedQuests.NotesOf(events, Creature, database);
    }

    [Test]
    public async Task AQuestOfSomebodyElseIsTold()
    {
        var notes = await NotesOf(QuestRelationObjectType.Creature, Of(SmartEventType.AcceptedQuest, Given), Of(SmartEventType.AcceptedQuest, Old), Of(SmartEventType.RewardQuest, Given));
        Assert.That(notes, Has.Count.EqualTo(2));
        Assert.That(notes[0], Does.StartWith("Event 1: the creature does not give the quest 790"));
        Assert.That(notes[1], Does.StartWith("Event 2: the creature is not the end of the quest 25130"));
    }

    [Test]
    public async Task AnObjectWithTheSameEntryIsSomebodyElse() =>
        Assert.That(await NotesOf(QuestRelationObjectType.GameObject, Of(SmartEventType.AcceptedQuest, Given)), Has.Count.EqualTo(1));

    [Test]
    public async Task AnyQuestIsRight() => Assert.That(await NotesOf(QuestRelationObjectType.Creature, Of(SmartEventType.AcceptedQuest, 0)), Is.Empty);
}
