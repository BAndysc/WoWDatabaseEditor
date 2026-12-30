using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using WDE.PacketViewer.Extraction.Phases;
using WDE.PacketViewer.Mcp.SniffEvents;
using WDE.QueryGenerators.Models;

namespace WDE.PacketViewer.Test.Extraction;

public class PhaseFinderTests
{
    private static SniffEvent Phases(long time, params uint[] phases) => new() { Packet = (int)time, TimeMs = time, Type = SniffEventType.PhaseShift, Phases = phases.ToList() };
    private static SniffEvent Quest(long time, SniffEventType type, uint quest) => new() { Packet = (int)time, TimeMs = time, Type = type, Quest = quest };
    private static SniffEvent Credit(long time, uint quest, uint credit) => new()
        { Packet = (int)time, TimeMs = time, Type = SniffEventType.QuestKillCredit, Quest = quest, Id = credit, Count = 1, Required = 1 };

    private static FoundPhase Find(uint phase, params SniffEvent[] events) =>
        PhaseFinder.Find(events, [new AreaChange(0, 0, 1, 10, 11)]).Single(p => p.Phase == phase);

    [TestCase("player", 1000, "vehicle")]
    [TestCase("player", 9000, null, Description = "too long before")]
    [TestCase("other", 1000, null)]
    public void TheVehicleOfACutsceneGivesIt(string rider, int before, string? vehicle)
    {
        SniffEvent[] events = [Phases(1000, 1), new() { Packet = 20000 - before, TimeMs = 20000 - before, Type = SniffEventType.VehicleEnter, Guid = rider, Target = "vehicle" }, Phases(20000, 1, 5)];
        Assert.That(PhaseFinder.Find(events, [new AreaChange(0, 0, 1, 10, 11)], "player").Single(p => p.Phase == 5).Vehicle, Is.EqualTo(vehicle));
    }

    [TestCase(12, 20000, 12)]
    [TestCase(12, 15000, null, Description = "some time before")]
    [TestCase(11, 20000, null, Description = "it is told again")]
    public void TheAreaCanBeTheReason(int area, long enteredAt, int? expected)
    {
        SniffEvent[] events = [Phases(1000, 1), Quest(19900, SniffEventType.QuestObjectivesComplete, 100), Phases(20000, 1, 5)];
        Assert.That(PhaseFinder.Find(events, [new AreaChange(0, 0, 1, 10, 11), new AreaChange((int)enteredAt, enteredAt, 1, 10, area)]).Single(p => p.Phase == 5).EnteredArea, Is.EqualTo(expected));
    }

    [Test]
    public void BetweenTwoQuests()
    {
        var phase = Find(5, Phases(1000, 1), Quest(5000, SniffEventType.QuestAccept, 100), Phases(20000, 1, 5), Quest(20001, SniffEventType.QuestObjectivesComplete, 100),
            Credit(20001, 100, 7), Quest(30000, SniffEventType.QuestReward, 100), Quest(40000, SniffEventType.QuestAccept, 200), Phases(40100, 1));
        Assert.That(phase.Zone, Is.EqualTo(10));
        Assert.That(phase.Contradictions, Is.Zero);
        Assert.That(phase.Conditions, Is.EqualTo(new[]
        {
            new FoundPhaseCondition(100, PhaseQuestStates.Complete | PhaseQuestStates.Rewarded, 0, false),
            new FoundPhaseCondition(200, PhaseQuestStates.Taken | PhaseQuestStates.Complete | PhaseQuestStates.Rewarded, 0, true)
        }));
    }

    [Test]
    public void BetweenTwoObjectivesOfAQuest()
    {
        var phase = Find(5, Phases(1000, 1), Quest(5000, SniffEventType.QuestAccept, 100), Credit(20000, 100, 7), Phases(20100, 1, 5), Credit(30000, 100, 8), Phases(30100, 1),
            Quest(40000, SniffEventType.QuestObjectivesComplete, 100));
        Assert.That(phase.Contradictions, Is.Zero);
        Assert.That(phase.Conditions, Is.EqualTo(new[]
        {
            new FoundPhaseCondition(100, PhaseQuestStates.Taken, 0, false), new FoundPhaseCondition(100, 0, 7, false), new FoundPhaseCondition(100, 0, 8, true)
        }));
    }

    [Test]
    public void AScriptAnswersToTheQuestAMomentLater()
    {
        var phase = Find(5, Phases(1000, 1), Quest(5000, SniffEventType.QuestAccept, 100), Quest(20000, SniffEventType.QuestObjectivesComplete, 100), Phases(22000, 1, 5));
        Assert.That(phase.Begin, Is.EqualTo(new PhaseStep(100, PhaseStepKind.Complete, 0)));
        Assert.That(phase.Contradictions, Is.Zero);
        Assert.That(Find(5, Phases(1000, 1), Quest(5000, SniffEventType.QuestAccept, 100), Phases(12000, 1, 5)).Begin, Is.Null, "too late");
    }

    [Test]
    public void OnlyWhileTheQuestIsTaken()
    {
        var phase = Find(5, Phases(1000, 1), Quest(5000, SniffEventType.QuestAccept, 100), Phases(5100, 1, 5), Quest(20000, SniffEventType.QuestObjectivesComplete, 100), Phases(20100, 1));
        Assert.That(phase.Conditions, Is.EqualTo(new[] { new FoundPhaseCondition(100, PhaseQuestStates.Taken, 0, false) }));
    }

    [Test]
    public void TheLastObjectiveCompletesTheQuest()
    {
        var phase = Find(5, Phases(1000, 1), Quest(5000, SniffEventType.QuestAccept, 100), Credit(20000, 100, 7), Phases(20100, 1, 5), Quest(30000, SniffEventType.QuestReward, 100));
        Assert.That(phase.Conditions, Is.EqualTo(new[] { new FoundPhaseCondition(100, PhaseQuestStates.Complete | PhaseQuestStates.Rewarded, 0, false) }));
    }

    [Test]
    public void GoneForAMomentIsNoChange()
    {
        var phase = Find(5, Phases(1000, 5), Phases(5000), Quest(5000, SniffEventType.QuestReward, 100), Phases(5200, 5));
        Assert.That(phase.Conditions, Is.Empty);
    }

    [Test]
    public void SeenWithoutItsQuestIsAContradiction()
    {
        // it comes again when the quest is over
        var phase = Find(5, Phases(1000, 1), Quest(5000, SniffEventType.QuestAccept, 100), Phases(5100, 1, 5), Quest(20000, SniffEventType.QuestReward, 100), Phases(20100, 1), Phases(60000, 1, 5));
        Assert.That(phase.Contradictions, Is.EqualTo(1));
        Assert.That(phase.Unexplained, Is.EqualTo(1));
    }

    [Test]
    public void WhoWasThereBeforeTheQuestWithoutItNeedsTheQuest()
    {
        var phase = Find(5, Phases(1000, 1), Phases(10000, 3), Quest(20000, SniffEventType.QuestAccept, 100), Phases(40000, 1, 5), Quest(60000, SniffEventType.QuestObjectivesComplete, 100), Phases(60100, 1));
        Assert.That(phase.IsBeginDeduced, Is.True);
        Assert.That(phase.Conditions, Is.EqualTo(new[] { new FoundPhaseCondition(100, PhaseQuestStates.Taken, 0, false) }));
        Assert.That(phase.Missing, Is.Zero);
    }

    [TestCase(1u, 1, Description = "the player came back")]
    [TestCase(2u, 0, Description = "another area")]
    public void SomethingElseEndedIt(uint other, int missing)
    {
        var phase = Find(5, Phases(1000, 1), Quest(20000, SniffEventType.QuestAccept, 100), Phases(20100, 1, 5), Phases(60000, 3), Phases(90000, other));
        Assert.That(phase.Missing, Is.EqualTo(missing));
    }

    [Test]
    public void AQuestInTheSameMomentByChanceIsNoCondition()
    {
        // it comes and goes with the area, long before the quest is taken
        var phase = Find(5, Phases(1000, 1), Phases(10000, 1, 5), Phases(20000, 1), Quest(40000, SniffEventType.QuestAccept, 100), Phases(40100, 1, 5), Phases(60000, 1));
        Assert.That(phase.Begin, Is.Null);
        Assert.That(phase.Conditions, Is.Empty);
        Assert.That((phase.Unexplained, phase.Contradictions), Is.EqualTo((4, 0)));
    }
}
