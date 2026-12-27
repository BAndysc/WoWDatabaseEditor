using System.Collections.Generic;
using NUnit.Framework;
using WDE.PacketViewer.Extraction.Drafts;
using WDE.PacketViewer.Extraction.Verification;
using WDE.PacketViewer.Mcp.SniffEvents;
using WowPacketParser.Proto;

namespace WDE.PacketViewer.Test.Extraction;

public class TriggerCheckTests
{
    private const uint Entry = 7, Quest = 100, Spell = 200;
    private const string Actor = "actor";
    private const long Start = 60000;

    private static SniffEvent Event(SniffEventType type, long time, uint? quest = null, string guid = Actor) =>
        new() { Type = type, TimeMs = time, Packet = (int)time, Entry = Entry, Guid = guid, Quest = quest, ObjectType = UniversalHighGuid.Creature };

    private static TriggerCheck Check(ScriptedTrigger trigger, params List<SniffEvent> events) => TriggerCheck.Of(trigger, events, Actor, Start);

    [TestCase(false, VerificationResult.Confirmed)]
    [TestCase(true, VerificationResult.Differs)]
    public void AChosenOptionIsNoHello(bool isChosen, VerificationResult result)
    {
        List<SniffEvent> events = [Event(SniffEventType.GossipHello, Start - 2000)];
        if (isChosen)
            events.Add(Event(SniffEventType.GossipSelect, Start - 10));
        Assert.That(Check(new ScriptedTrigger(SceneTriggerKind.GossipHello), events).Result, Is.EqualTo(result));
    }

    [Test]
    public void TheQuestIsCompared()
    {
        var accept = Event(SniffEventType.QuestAccept, Start - 1000, Quest);
        Assert.That(Check(new ScriptedTrigger(SceneTriggerKind.QuestAccept, Quest), accept).Result, Is.EqualTo(VerificationResult.Confirmed));
        var wrong = Check(new ScriptedTrigger(SceneTriggerKind.QuestAccept, Quest + 1), accept);
        Assert.That((wrong.Result, wrong.Sniff, wrong.Packet), Is.EqualTo((VerificationResult.Differs, $"quest {Quest} is accepted", (int?)(Start - 1000))));
        // long before
        Assert.That(Check(new ScriptedTrigger(SceneTriggerKind.QuestAccept, Quest), Event(SniffEventType.QuestAccept, 1000, Quest)).Result, Is.EqualTo(VerificationResult.Differs));
    }

    [TestCase(Start - 1000, VerificationResult.Confirmed)]
    [TestCase(1000, VerificationResult.Differs, Description = "at another time only")]
    [TestCase(null, VerificationResult.CantTell, Description = "never")]
    public void AnAreaTriggerWhichWasEnteredAtAnotherTimeIsWrong(long? entered, VerificationResult result)
    {
        const uint areaTrigger = 5;
        List<SniffEvent> events = [];
        if (entered is { } time)
        {
            var enter = Event(SniffEventType.PlayerEnterAreatrigger, time);
            enter.Id = areaTrigger;
            events.Add(enter);
        }
        Assert.That(Check(new ScriptedTrigger(SceneTriggerKind.AreaTrigger, areaTrigger), events).Result, Is.EqualTo(result));
    }

    [TestCase(Entry, VerificationResult.Confirmed)]
    [TestCase(Entry + 1, VerificationResult.Differs)]
    public void OnlyTheGiverOfTheQuestGetsTheEvent(uint owner, VerificationResult result)
    {
        var trigger = new ScriptedTrigger(SceneTriggerKind.QuestAccept, Quest) { Giver = owner };
        Assert.That(Check(trigger, Event(SniffEventType.QuestAccept, Start - 1000, Quest)).Result, Is.EqualTo(result));
    }

    [Test]
    public void OnlyTheSpawnOfTheActorCounts()
    {
        var trigger = new ScriptedTrigger(SceneTriggerKind.Spawn);
        Assert.That(Check(trigger, Event(SniffEventType.Spawn, Start - 100, guid: "other")).Result, Is.EqualTo(VerificationResult.Differs));
        Assert.That(Check(trigger, Event(SniffEventType.Spawn, Start - 100)).Result, Is.EqualTo(VerificationResult.Confirmed));
    }

    [Test]
    public void TheFightOfTheActorCounts()
    {
        var trigger = ScriptedTrigger.Of(new WDE.PacketViewer.Extraction.Drafts.Models.EventAiEvent { Id = WDE.PacketViewer.Extraction.Drafts.Models.EventAiEventType.Aggro })!;
        Assert.That(Check(trigger, Event(SniffEventType.Spawn, Start - 100)).Result, Is.EqualTo(VerificationResult.Differs));
        Assert.That(Check(trigger, Event(SniffEventType.AiReaction, Start - 100)).Result, Is.EqualTo(VerificationResult.Confirmed));
    }

    [Test]
    public void ASpellMustHitTheActor()
    {
        var cast = Event(SniffEventType.SpellCast, Start - 100, guid: "player");
        cast.Spell = Spell;
        var trigger = new ScriptedTrigger(SceneTriggerKind.UseItem, Spell);
        Assert.That(Check(trigger, cast).Result, Is.EqualTo(VerificationResult.CantTell));
        cast.Targets = [Actor];
        Assert.That(Check(trigger, cast).Result, Is.EqualTo(VerificationResult.Confirmed));
    }
}
