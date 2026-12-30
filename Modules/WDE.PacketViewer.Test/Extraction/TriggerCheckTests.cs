using System.Collections.Generic;
using NUnit.Framework;
using WDE.PacketViewer.Extraction.Drafts;
using WDE.PacketViewer.Extraction.Drafts.Models;
using WDE.Common.Database;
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

    [TestCase(0, 0, VerificationResult.Confirmed)]
    [TestCase(1000, 0, VerificationResult.Confirmed)]
    [TestCase(2700, 0, VerificationResult.Differs)]
    [TestCase(2700, 2000, VerificationResult.Confirmed, Description = "a random pause")]
    [TestCase(-1000, 0, VerificationResult.Confirmed)]
    [TestCase(-2700, 0, VerificationResult.Differs, Description = "it would have to start before")]
    public void AScriptWhichHadToStartLaterLacksAPause(int delay, int slack, VerificationResult expected)
    {
        var trigger = new ScriptedTrigger(SceneTriggerKind.QuestAccept, Quest);
        Assert.That(TriggerCheck.Of(trigger, [Event(SniffEventType.QuestAccept, Start - delay, Quest)], Actor, Start, slack).Result, Is.EqualTo(expected));
    }

    [TestCase(1400, VerificationResult.Differs)]
    [TestCase(200, VerificationResult.Confirmed, Description = "the packet came later")]
    [TestCase(-3000, VerificationResult.Confirmed)]
    public void NothingStartsWhatWasBeforeIt(int beforeMs, VerificationResult expected)
    {
        const uint finished = 99;
        var trigger = new ScriptedTrigger(SceneTriggerKind.QuestAccept, Quest);
        List<SniffEvent> events = [Event(SniffEventType.QuestReward, Start - 2000, finished), Event(SniffEventType.QuestAccept, Start, Quest)];
        var check = TriggerCheck.Of(trigger, events, Actor, Start).WhenAllComesBefore(trigger, events, Actor, new HashSet<string> { Actor }, Start - 1400, Start, Start - beforeMs);
        Assert.That((check.Result, check.Sniff), Is.EqualTo((expected, expected == VerificationResult.Differs ? $"quest {finished} is rewarded" : null)));
    }

    [TestCase(60000, false, false, true)]
    [TestCase(35000, false, false, false)]
    [TestCase(60000, false, true, false, Description = "a fight stops the timer")]
    [TestCase(10000, true, false, false, Description = "it can be the third time")]
    [TestCase(10000, false, false, true)]
    public void ATimerIsComparedWithTheSpawn(int timer, bool repeats, bool fights, bool isWrong)
    {
        List<SniffEvent> events = [Event(SniffEventType.Spawn, Start - 35000)];
        if (fights)
            events.Add(Event(SniffEventType.CombatEnter, Start - 20000));
        var start = new ScriptedStart(ScriptedStartKind.Timer, new TimeRange(timer, timer), repeats);
        Assert.That(start.Check(events, Actor, Start)?.Result, Is.EqualTo(isWrong ? VerificationResult.Differs : (VerificationResult?)null));
        // nobody knows how long it was there
        Assert.That(start.Check([], Actor, Start), Is.Null);
    }

    [TestCase(EventAiEventType.Timer, 0, EventAiEventFlags.None, true)]
    [TestCase(EventAiEventType.TimerOutOfCombat, 1000, EventAiEventFlags.None, true)]
    [TestCase(EventAiEventType.Timer, 0, EventAiEventFlags.Repeatable, false)]
    [TestCase(EventAiEventType.Timer, 5000, EventAiEventFlags.None, false)]
    [TestCase(EventAiEventType.TimerInCombat, 0, EventAiEventFlags.None, false)]
    public void AShortTimerIsTheSpawn(EventAiEventType type, int first, EventAiEventFlags flags, bool isAtSpawn) =>
        Assert.That(ScriptedStart.Of(new EventAiEvent { Id = type, Params = [first, first], Flags = flags })?.IsAtSpawn == true, Is.EqualTo(isAtSpawn));

    [Test]
    public void AClickOnAnotherCreatureIsNoStart()
    {
        var trigger = new ScriptedTrigger(SceneTriggerKind.SpellClick, Entry: Entry);
        List<SniffEvent> events = [Event(SniffEventType.PlayerSpellClick, Start - 3000), Event(SniffEventType.PlayerSpellClick, Start + 100, guid: "another")];
        Assert.That(TriggerCheck.TimeOf(trigger, events, Actor, Start), Is.EqualTo(Start - 3000));
    }

    [TestCase(Start - 100, VerificationResult.Confirmed, Description = "the click on the first one brought it")]
    [TestCase(Start - 3000, VerificationResult.Differs, Description = "it was there already")]
    public void AClickCanBringTheActor(long spawned, VerificationResult result)
    {
        List<SniffEvent> events = [Event(SniffEventType.Spawn, spawned), Event(SniffEventType.PlayerSpellClick, Start - 1000, guid: "another")];
        events.Sort((a, b) => a.TimeMs.CompareTo(b.TimeMs));
        Assert.That(Check(new ScriptedTrigger(SceneTriggerKind.SpellClick, Entry: Entry), events).Result, Is.EqualTo(result));
    }

    [TestCase(false, true)]
    [TestCase(true, false)]
    public void OnlyAFightCanBeLeft(bool fights, bool isWrong)
    {
        List<SniffEvent> events = [Event(SniffEventType.Spawn, Start - 35000)];
        if (fights)
            events.Add(Event(SniffEventType.CombatExit, Start));
        Assert.That(new ScriptedStart(ScriptedStartKind.Evade).Check(events, Actor, Start) != null, Is.EqualTo(isWrong));
    }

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

    [TestCase(Entry, VerificationResult.Confirmed)]
    [TestCase(Entry + 1, VerificationResult.Differs)]
    public void OnlyTheOwnerOfTheGossipGetsTheEvent(uint owner, VerificationResult result)
    {
        var script = new SmartSceneReference((int)owner, SmartScriptType.Creature, 0);
        var trigger = ScriptedTrigger.Of(new SmartEvent { Id = SmartEventType.GossipSelect, Params = [5, 0] }, script)!;
        var selected = Event(SniffEventType.GossipSelect, Start - 100);
        selected.Id = 5;
        Assert.That(Check(trigger, selected).Result, Is.EqualTo(result));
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

    /// <summary>The player uses the item again, on somebody else.</summary>
    [Test]
    public void TheHitTellsMoreThanTheUseOfTheItem()
    {
        var hit = new SniffEvent { Type = SniffEventType.SpellCast, TimeMs = Start - 2000, Guid = "player", Spell = Spell, Target = Actor, ObjectType = UniversalHighGuid.Player };
        var use = new SniffEvent { Type = SniffEventType.PlayerUseItem, TimeMs = Start + 500, Spell = Spell };
        Assert.That(TriggerCheck.TimeOf(new ScriptedTrigger(SceneTriggerKind.UseItem, Spell), [hit, use], Actor, Start), Is.EqualTo(hit.TimeMs));
    }
}
