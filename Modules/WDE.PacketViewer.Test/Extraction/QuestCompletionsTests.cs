using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using WDE.Common.Database;
using WDE.PacketViewer.Extraction.Drafts;
using WDE.PacketViewer.Mcp.SniffEvents;
using WowPacketParser.Proto;

namespace WDE.PacketViewer.Test.Extraction;

public class QuestCompletionsTests
{
    private const uint Quest = 12688, Helice = 28787;
    private const long Start = 5000;
    private const string Actor = "helice";

    private static List<SceneStep> Add(SceneStepKind kind, long after, string? giver, params SniffEvent[] others)
    {
        List<SceneStep> steps = [new() { Kind = SceneStepKind.Talk, Entry = Helice, Actor = Actor, Time = 0 }, new() { Kind = kind, Entry = Helice, Actor = Actor, Time = 60000 + after }];
        List<SniffEvent> events = [new() { Type = SniffEventType.QuestAccept, Packet = 1, TimeMs = 0, Quest = Quest, Guid = giver }, .. others,
            new() { Type = SniffEventType.QuestObjectivesComplete, Packet = 9, TimeMs = Start + 60000, Quest = Quest }];
        QuestCompletions.Add(steps, Start, [Actor], events, 2, 10, []);
        return steps;
    }

    [TestCase(SceneStepKind.Talk, 125, null, 1, Description = "the line comes a moment later")]
    [TestCase(SceneStepKind.Talk, -20, null, 2)]
    [TestCase(SceneStepKind.Turn, 0, Actor, 1)]
    [TestCase(SceneStepKind.Turn, 0, null, -1, Description = "nothing tells that the quest is of this actor")]
    [TestCase(SceneStepKind.Talk, 2000, Actor, -1)]
    public void TheActorCompletesItWithItsStep(SceneStepKind kind, long after, string? giver, int index)
    {
        var steps = Add(kind, after, giver);
        Assert.That(steps.FindIndex(s => s.Kind == SceneStepKind.CompleteQuest), Is.EqualTo(index));
        if (index != -1)
            Assert.That((steps[index].Id, steps[index].Time, steps[index].Packet), Is.EqualTo((Quest, 60000 + after, 9)));
    }

    /// <summary>The cores after WotLK look at the flags of the template and ignore the special ones.</summary>
    [TestCase(QuestFlags.CompletionEvent, true, null)]
    [TestCase(QuestFlags.CompletionAreaTrigger, true, null)]
    [TestCase(QuestFlags.Sharable, true, "quest_template.Flags")]
    [TestCase(QuestFlags.CompletionEvent, false, "special flag 2")]
    public void TheFlagIsWhereTheCoreLooksForIt(QuestFlags flags, bool isInFlags, string? told) =>
        Assert.That(QuestCompletions.NoteOfFlag(new AbstractQuestTemplate { Entry = Quest, Flags = flags }, isInFlags), told == null ? Is.Null : Does.Contain(told));

    [Test]
    public void SomethingElseCanCompleteIt([Values(SniffEventType.PlayerEnterAreatrigger, SniffEventType.Loot, SniffEventType.GameobjectState, SniffEventType.QuestKillCredit, SniffEventType.ItemReceived)] SniffEventType cause) =>
        Assert.That(Add(SceneStepKind.Talk, 0, Actor, new SniffEvent { Type = cause, Packet = 8, TimeMs = Start + 59700, Quest = Quest }), Has.Count.EqualTo(2));
}
