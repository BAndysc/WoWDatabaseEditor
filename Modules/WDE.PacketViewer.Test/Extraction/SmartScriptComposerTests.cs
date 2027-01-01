using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using NSubstitute;
using NUnit.Framework;
using WDE.Common.Database;
using WDE.Common.Services.Mcp;
using WDE.PacketViewer.Extraction;
using WDE.PacketViewer.Extraction.Drafts;
using WDE.PacketViewer.Extraction.Drafts.Models;
using WDE.PacketViewer.Extraction.Verification;

namespace WDE.PacketViewer.Test.Extraction;

public class SmartScriptComposerTests
{
    private const uint Bolt = 100, NewBolt = 200;
    private const string Existing = """{"events": [{"id": 0, "readable": "x", "params": [1], "actions": [{"id": 11, "params": [100], "target": {"id": 5}}]}]}""";
    private readonly IMcpToolCaller tools = Substitute.For<IMcpToolCaller>();
    private SmartScriptComposer composer = null!;

    [SetUp]
    public void Setup()
    {
        tools.Call(default!, default!).ReturnsForAnyArgs(Existing);
        composer = new SmartScriptComposer(tools, new WrathSmartScriptDialect());
    }

    private static SniffScriptDraft Draft(SmartScriptType type, uint spell) => new()
    {
        Tool = ScriptTools.SmartScriptUpdate,
        Arguments = new SmartScriptDraft(1, type, new SmartScript([new SmartEvent
        {
            Id = SmartEventType.UpdateInCombat, Actions = [new SmartAction(SmartActionType.Cast, [spell]) { Target = new SmartTarget(SmartTargetType.Victim) }]
        }]))
    };

    private static JsonArray EventsOf(SniffScriptDraft draft) => draft.ToJson()["script"]!["events"]!.AsArray();

    [Test]
    public async Task OnlyTheScriptOfTheCreatureKeepsItsEvents()
    {
        var (drafts, kept, _) = await composer.KeepExisting([Draft(SmartScriptType.Creature, NewBolt), Draft(SmartScriptType.TimedActionList, NewBolt)]);

        Assert.That(drafts.Select(d => EventsOf(d).Count), Is.EqualTo(new[] { 2, 1 }));
        Assert.That(kept, Is.EqualTo(new[] { new KeptEvents(1, 1) }));
        Assert.That(EventsOf(drafts[0])[0]!["readable"], Is.Null);
    }

    /// <summary>Like 2784201 of Fenrick, who kneels for 19.5 s and not for 11 s: pause for 13 s, kneel, stand up.</summary>
    [TestCase(13_000, 19_500)]
    [TestCase(60_000, 60_000)]
    [TestCase(5_000, 5_000, Description = "it did not wait for the end of the list before")]
    public async Task ALongerListPausesThePathForLonger(int pause, int longer)
    {
        tools.Call(default!, default!).ReturnsForAnyArgs(DraftJson.ToJson(new SmartScript([
            new SmartEvent { Id = SmartEventType.UpdateInCombat, Params = [0, 0, 0, 0], Actions = [new SmartAction(SmartActionType.WaypointPause, [pause])] },
            new SmartEvent { Id = SmartEventType.UpdateInCombat, Params = [11_000, 11_000, 0, 0], Actions = [new SmartAction(SmartActionType.Cast, [Bolt])] }])).ToJsonString());

        var list = (await composer.WithWaits(new SeenList("TimedActionList 5", [new SeenRow(0, default, 0), new SeenRow(1, new TimeRange(11_000, 11_000), 19_422)], null)))!;

        Assert.That(list.Waits, Is.EqualTo(new[] { new CorrectedWait(1, new TimeRange(11_000, 11_000), new TimeRange(19_500, 19_500)) }));
        var script = ScriptDrafts.Of([list.Draft]).Of<SmartScriptDraft>(ScriptTools.SmartScriptUpdate).Single();
        Assert.That((script.EntryOrGuid, script.ScriptType), Is.EqualTo((5, SmartScriptType.TimedActionList)));
        Assert.That(script.Script.Events[0].Actions![0].Params[0], Is.EqualTo(longer));
        Assert.That(script.Script.Events[1].Params, Is.EqualTo(new long[] { 19_500, 19_500, 0, 0 }));
    }

    /// <summary>Like 2724800 of Levine: she turns some seconds after her emote state ends, the editor shows both as one event.</summary>
    [Test]
    public async Task ALaterActionOfAnEventBecomesItsOwn()
    {
        tools.Call(default!, default!).ReturnsForAnyArgs(DraftJson.ToJson(new SmartScript([
            new SmartEvent { Id = SmartEventType.UpdateInCombat, Params = [0, 0, 0, 0], Actions = [new SmartAction(SmartActionType.Cast, [1]), new SmartAction(SmartActionType.Cast, [2]), new SmartAction(SmartActionType.Cast, [3])] },
            new SmartEvent { Id = SmartEventType.UpdateInCombat, Params = [4000, 4000, 0, 0], Actions = [new SmartAction(SmartActionType.Cast, [4])] }])).ToJsonString());

        var list = (await composer.WithWaits(new SeenList("TimedActionList 5",
            [new SeenRow(0, default, 0), new SeenRow(0, default, 100) { Action = 1 }, new SeenRow(0, default, 3000) { Action = 2 }, new SeenRow(1, new TimeRange(4000, 4000), 4000)], null)))!;

        Assert.That(list.Waits, Is.EqualTo(new[] { new CorrectedWait(0, default, new TimeRange(3000, 3000)) { IsSplit = true }, new CorrectedWait(1, new TimeRange(4000, 4000), new TimeRange(1000, 1000)) }));
        var events = ScriptDrafts.Of([list.Draft]).Of<SmartScriptDraft>(ScriptTools.SmartScriptUpdate).Single().Script.Events;
        Assert.That(events.Select(e => (e.Params![0], string.Join(' ', e.Actions!.Select(a => a.Params[0])))), Is.EqualTo(new[] { (0L, "1 2"), (3000L, "3"), (1000L, "4") }));
    }

    [Test]
    public async Task ATextWhichNoEventSaysIsNotAdded()
    {
        var text = new CreatureTextRow { Entry = 1, Group = 3, Id = 0, Text = "x", Type = 12, Language = 0, Emote = 0, Sound = 0, BroadcastTextId = 0 };
        var draft = new SniffScriptDraft
        {
            Tool = ScriptTools.SmartScriptUpdate,
            Arguments = new SmartScriptDraft(1, SmartScriptType.Creature, new SmartScript([
                new SmartEvent { Id = SmartEventType.Aggro, Actions = [new SmartAction(SmartActionType.Talk, [3])] },
                new SmartEvent { Id = SmartEventType.Health, Actions = [new SmartAction(SmartActionType.Talk, [4])] }]))
        };

        var merged = await composer.Merge(1, [SniffScriptDraft.Insert(CreatureTextRow.Table, [text, text with { Group = 4 }]), draft], new MergePlan([new TakenEvent(0, null, [], "")], []));

        Assert.That(ScriptDrafts.Of(merged).RowsOf<CreatureTextRow>(CreatureTextRow.Table).Select(row => row.Group), Is.EqualTo(new[] { 3 }));
    }

    [Test]
    public async Task AListWhichNoEventStartsIsNotAdded()
    {
        SniffScriptDraft Script(long id, SmartScriptType type, params SmartEvent[] events) => new() { Tool = ScriptTools.SmartScriptUpdate, Arguments = new SmartScriptDraft(id, type, new SmartScript(events)) };
        SmartEvent Starts(SmartEventType when, long list) => new() { Id = when, Actions = [new SmartAction(SmartActionType.CallTimedActionList, [list])] };
        var list = new SmartEvent { Id = SmartEventType.UpdateInCombat, Actions = [new SmartAction(SmartActionType.Emote, [1])] };

        var merged = await composer.Merge(1, [Script(100, SmartScriptType.TimedActionList, list), Script(101, SmartScriptType.TimedActionList, list),
            Script(1, SmartScriptType.Creature, Starts(SmartEventType.Aggro, 100), Starts(SmartEventType.Death, 101))], new MergePlan([new TakenEvent(1, null, [], "")], []));

        Assert.That(merged.Select(d => (long)d.ToJson()["entryOrGuid"]!), Is.EqualTo(new[] { 101L, 1 }));
    }

    [TestCase(1, 1)]
    [TestCase(2, 2)]
    public async Task AnEventWhichOnlySaysTheSameIsReplaced(int group, int events)
    {
        tools.Call(default!, default!).ReturnsForAnyArgs($$"""{"events": [{"id": {{(int)SmartEventType.JustSummoned}}, "actions": [{"id": 1, "params": [{{group}}]}]}]}""");
        var draft = new SniffScriptDraft
        {
            Tool = ScriptTools.SmartScriptUpdate,
            Arguments = new SmartScriptDraft(1, SmartScriptType.Creature, new SmartScript([new SmartEvent { Id = SmartEventType.JustSummoned, Actions = [new SmartAction(SmartActionType.Talk, [1])] }]))
        };

        Assert.That(EventsOf((await composer.KeepExisting([draft])).Drafts.Single()).Count, Is.EqualTo(events));
    }

    /// <summary>Both would run.</summary>
    [TestCase(SmartEventType.Reset, 0)]
    [TestCase(SmartEventType.Reset, null, SmartActionType.SetInvincibilityHealth, Description = "it only keeps the creature alive")]
    [TestCase(SmartEventType.Respawn, 0)]
    [TestCase(SmartEventType.Death, null)]
    [TestCase(SmartEventType.UpdateInCombat, null)]
    public async Task TellsWhatRunsInTheSameMoment(SmartEventType existing, int? place, SmartActionType drafted = SmartActionType.Talk)
    {
        tools.Call(default!, default!).ReturnsForAnyArgs($$"""{"events": [{"id": {{(int)existing}}, "actions": [{"id": 45, "params": [0, 1]}]}]}""");
        var draft = new SniffScriptDraft
        {
            Tool = ScriptTools.SmartScriptUpdate,
            Arguments = new SmartScriptDraft(1, SmartScriptType.Creature, new SmartScript([
                new SmartEvent { Id = SmartEventType.JustSummoned, Actions = [new SmartAction(drafted, [1])] }, new SmartEvent { Id = SmartEventType.UpdateInCombat, Actions = [new SmartAction(SmartActionType.Talk, [2])] }]))
        };

        Assert.That((await composer.KeepExisting([draft])).Kept.Single().InSameMoment, Is.EqualTo(place));
    }

    [TestCase(3, 1)]
    [TestCase(4, 2, Description = "the same at another point of the path")]
    public async Task AnEventOfAPointIsOnlyReplacedByOneOfThatPoint(int point, int events)
    {
        tools.Call(default!, default!).ReturnsForAnyArgs($$"""{"events": [{"id": {{(int)SmartEventType.WaypointReached}}, "params": [3, 100], "actions": [{"id": 1, "params": [1]}]}]}""");
        var draft = new SniffScriptDraft
        {
            Tool = ScriptTools.SmartScriptUpdate,
            Arguments = new SmartScriptDraft(1, SmartScriptType.Creature, new SmartScript([new SmartEvent { Id = SmartEventType.WaypointReached, Params = [point, 100], Actions = [new SmartAction(SmartActionType.Talk, [1])] }]))
        };

        Assert.That(EventsOf((await composer.KeepExisting([draft])).Drafts.Single()).Count, Is.EqualTo(events));
    }

    [TestCase(27384, 1, "", 1, Description = "the list only does what the draft does")]
    [TestCase(27385, 1, "", 2, Description = "another quest")]
    [TestCase(27384, 2, "", 2, Description = "another line")]
    [TestCase(27384, 1, """, {"id": 0, "actions": [{"id": 72}]}""", 2, Description = "it also closes the gossip window")]
    public async Task AnEventWithATimedListIsReplacedWhenTheDraftHasAllOfIt(int quest, int group, string more, int events)
    {
        const long list = 100;
        tools.Call(default!, default!).ReturnsForAnyArgs(call => call.Arg<object>() is SmartScriptReference { ScriptType: SmartScriptType.TimedActionList, EntryOrGuid: list }
            ? $$"""{"events": [{"id": 0, "actions": [{"id": 1, "params": [{{group}}]}]}{{more}}]}"""
            : $$"""{"events": [{"id": {{(int)SmartEventType.RewardQuest}}, "params": [{{quest}}], "actions": [{"id": 80, "params": [{{list}}]}]}]}""");
        var draft = new SniffScriptDraft
        {
            Tool = ScriptTools.SmartScriptUpdate,
            Arguments = new SmartScriptDraft(1, SmartScriptType.Creature, new SmartScript([new SmartEvent { Id = SmartEventType.RewardQuest, Params = [27384], Actions = [new SmartAction(SmartActionType.Talk, [1])] }]))
        };

        var extended = await composer.KeepExisting([draft]);

        Assert.That(EventsOf(extended.Drafts.Single()).Count, Is.EqualTo(events));
        Assert.That(extended.Replaced, Is.EqualTo(events == 1 ? new[] { new ReplacedEvent(1, 0) } : []));
    }

    [TestCase(SmartEventType.Death, (int)SmartTargetType.Self)]
    [TestCase(SmartEventType.Aggro, 5)]
    public async Task ADeadCreatureHasNoVictim(SmartEventType when, int target)
    {
        var draft = new SniffScriptDraft
        {
            Tool = ScriptTools.SmartScriptUpdate,
            Arguments = new SmartScriptDraft(1, SmartScriptType.Creature, new SmartScript([new SmartEvent { Id = when, Actions = [new SmartAction(SmartActionType.Cast, [Bolt]) { Target = new SmartTarget(SmartTargetType.Self) }] }]))
        };

        var e = EventsOf((await composer.Merge(1, [draft], new MergePlan([new TakenEvent(0, 0, [], "why", ScriptFaults.Moment)], []))).Single()).Single()!;

        Assert.That((int)e["actions"]![0]!["target"]!["id"]!, Is.EqualTo(target));
    }

    [TestCase(ScriptFaults.Repeat, 5)]
    [TestCase(ScriptFaults.Moment, 5)]
    [TestCase(ScriptFaults.Target, (int)SmartTargetType.Victim)]
    public async Task TheTargetIsKeptWhenItIsNotWrong(ScriptFaults faults, int target)
    {
        var plan = new MergePlan([new TakenEvent(0, 0, [], "why", faults)], []);

        var e = EventsOf((await composer.Merge(1, [Draft(SmartScriptType.Creature, Bolt)], plan)).Single()).Single()!;

        Assert.That((int)e["actions"]![0]!["target"]!["id"]!, Is.EqualTo(target));
    }

    /// <summary>A range event of EventAI: from 0 to 40 yd every 1 - 2 s, the main spell with a rare flag.</summary>
    private const string OfUser = """{"script": {"events": [{"id": 9, "chance": 80, "flags": 1027, "phaseMask": 2, "params": [{"index": 0, "value": 0}, {"index": 1, "value": 40}, {"index": 2, "value": 1000}, {"index": 3, "value": 2000}], "actions": [{"id": 11, "params": [{"index": 0, "value": 100}, {"index": 1, "value": 4}, {"index": 2, "value": 1312}]}]}]}}""";

    /// <summary>The user has 1 - 2 s, the draft 7 - 9 s.</summary>
    [TestCase(3800, 3800, 1, 1000, 4000)]
    // (so far from it, there is no range with both)
    [TestCase(20000, 20000, 1, 7000, 9000)]
    // (a guess of the draft which is wider than that tells even less)
    [TestCase(4100, 4100, 1, 1000, 4500, 1000, 90000)]
    // (fights without a cast tell that the user is wrong, and the draft is made around the only pause)
    [TestCase(8000, 8000, 1, 7000, 9000)]
    [TestCase(7500, 8800, 5, 7000, 9000)]
    [TestCase(1200, 2300, 5, 1000, 2500)]
    // (1.8 s is in the range of the user, too)
    [TestCase(600, 1800, 5, 500, 2000, 500, 1300, 1100)]
    [TestCase(600, 1800, 5, 500, 1300, 500, 1300, 700)]
    public async Task FewTimesOnlyMakeTheRangeWider(int seenMin, int seenMax, int count, int min, int max, int draftMin = 7000, int draftMax = 9000, int? median = null)
    {
        var e = await Corrected(ScriptFaults.Repeat, new SeenTimes { Count = count + 1, Repeat = new SeenRange(seenMin, seenMax, median), RepeatCount = count }, RangeEvent(draftMin, draftMax));
        Assert.That(e.Params, Is.EqualTo(new long[] { 0, 40, min, max }));
    }

    /// <summary>The user has 11 - 16 s at first, then every 20 - 30 s.</summary>
    [TestCase(ScriptFaults.FirstTime, 4900, null, 4500, 16000, 20000, 30000)]
    // (so early it is no accident)
    [TestCase(ScriptFaults.FirstTime, 1000, null, 0, 2000, 20000, 30000)]
    // (only pauses were seen, they tell nothing about the first time)
    [TestCase(ScriptFaults.FirstTime | ScriptFaults.Repeat, null, 15800, 11000, 16000, 15500, 30000)]
    public async Task WhatWasNotSeenStays(ScriptFaults faults, int? first, int? pause, int firstMin, int firstMax, int repeatMin, int repeatMax)
    {
        static EventAiEvent Timer(params long[] times) => new() { Id = EventAiEventType.TimerInCombat, Flags = EventAiEventFlags.Repeatable, Params = [.. times], Actions = [new EventAiAction(EventAiActionType.Cast, [Bolt, 1, 0])] };
        var seen = new SeenTimes
        {
            Count = 2, First = first is { } f ? new SeenRange(f, f, f) : null, FirstCount = first == null ? 0 : 1, Repeat = pause is { } p ? new SeenRange(p, p, p) : null, RepeatCount = pause == null ? 0 : 1
        };
        tools.Call(default!, default!).ReturnsForAnyArgs(new JsonObject { ["script"] = DraftJson.ToJson(new EventAiScript([Timer(11000, 16000, 20000, 30000)])) }.ToJsonString());
        var draft = new SniffScriptDraft { Tool = ScriptTools.EventAiUpdate, Arguments = new EventAiDraft(1, new EventAiScript([Timer(0, 2000, 15500, 17500)])) };
        var e = EventsOf((await EventAiComposerTests.Composer(tools).Merge(1, [draft], new MergePlan([new TakenEvent(0, 0, [], "why", faults) { Seen = seen }], []))).Single()).Single()!;
        Assert.That(DraftJson.Read<EventAiEvent>(e.ToJsonString()).Params, Is.EqualTo(new long[] { firstMin, firstMax, repeatMin, repeatMax }));
    }

    private static EventAiEvent RangeEvent(int repeatMin, int repeatMax) => new()
    {
        Id = EventAiEventType.Range, Flags = EventAiEventFlags.CombatAction | EventAiEventFlags.Repeatable, Params = [5, 30, repeatMin, repeatMax],
        Actions = [new EventAiAction(EventAiActionType.Cast, [Bolt, 1, 0])]
    };

    private async Task<EventAiEvent> Corrected(ScriptFaults faults, SeenTimes? seen = null, EventAiEvent? drafted = null)
    {
        tools.Call(default!, default!).ReturnsForAnyArgs(OfUser);
        var draft = new SniffScriptDraft
        {
            Tool = ScriptTools.EventAiUpdate, Arguments = new EventAiDraft(1, new EventAiScript([drafted ?? RangeEvent(7000, 9000)]))
        };
        var e = EventsOf((await EventAiComposerTests.Composer(tools).Merge(1, [draft], new MergePlan([new TakenEvent(0, 0, [], "why", faults) { Seen = seen }], []))).Single()).Single()!;
        Assert.That((int)e["phaseMask"]!, Is.EqualTo(2));
        return DraftJson.Read<EventAiEvent>(e.ToJsonString());
    }

    /// <summary>The fights of the sniff were too short for a second cast: the pauses of the user stay.</summary>
    [Test]
    public async Task PausesWhichNobodySawStay()
    {
        var e = await Corrected(ScriptFaults.Moment, new SeenTimes { Count = 1, First = new SeenRange(3000, 3000, null), FirstCount = 1 });
        Assert.That(e.Params, Is.EqualTo(new long[] { 5, 30, 1000, 2000 }));
    }

    /// <summary>The user has 1 - 2 s.</summary>
    [TestCase(1500, 1000, 2000)]
    [TestCase(400, 7000, 9000)]
    [TestCase(8000, 7000, 9000)]
    public async Task PausesWhichFitStay(int seen, int min, int max)
    {
        var e = await Corrected(ScriptFaults.Moment, new SeenTimes { Count = 2, Repeat = new SeenRange(seen, seen, null), RepeatCount = 1 });
        Assert.That(e.Params, Is.EqualTo(new long[] { 5, 30, min, max }));
    }

    /// <summary>The user has 1 - 2 s. The creature can be busy, but its timer never comes too early.</summary>
    [TestCase(400, 9000, 1500, 0, 2000)]
    [TestCase(8000, 9000, 8500, 8000, 9000)]
    [TestCase(100, 200, 150, 0, 500)]
    public async Task TwoPausesChangeOnlyWhatTheyDisprove(int shortest, int longest, int median, int min, int max)
    {
        var e = await Corrected(ScriptFaults.Repeat, new SeenTimes { Count = 3, Repeat = new SeenRange(shortest, longest, median), RepeatCount = 2 });
        Assert.That((e.Params[2], e.Params[3]), Is.EqualTo(((long)min, (long)max)));
    }

    /// <summary>It casts at the beginning of each fight, and nothing is known about its pauses.</summary>
    [Test]
    public async Task ATimerOfTheBeginningKeepsItsPauses()
    {
        var aggro = new EventAiEvent { Id = EventAiEventType.Aggro, Flags = EventAiEventFlags.CombatAction, Actions = [new EventAiAction(EventAiActionType.Cast, [Bolt, 1, 0])] };
        var e = await Corrected(ScriptFaults.FirstTime, new SeenTimes { Count = 6, First = new SeenRange(0, 0, null), FirstCount = 6 }, aggro);
        Assert.That(e.Id, Is.EqualTo(EventAiEventType.Range));
        Assert.That(e.Params, Is.EqualTo(new long[] { 0, 40, 1000, 2000 }), "the first two are a distance, and no time");
    }

    /// <summary>The script casts it once at the beginning of the fight, and the sniff again and again while the enemy is in range.</summary>
    [Test]
    public async Task TheDistanceOfTheDraftIsNoFirstTime()
    {
        tools.Call(default!, default!).ReturnsForAnyArgs(new JsonObject { ["script"] = DraftJson.ToJson(new EventAiScript([
            new EventAiEvent { Id = EventAiEventType.Aggro, Flags = EventAiEventFlags.CombatAction, Actions = [new EventAiAction(EventAiActionType.Cast, [Bolt, 1, 0])] }])) }.ToJsonString());
        var draft = new SniffScriptDraft { Tool = ScriptTools.EventAiUpdate, Arguments = new EventAiDraft(1, new EventAiScript([RangeEvent(7000, 9000)])) };
        var plan = new MergePlan([new TakenEvent(0, 0, [], "why", ScriptFaults.Repeat) { Seen = new SeenTimes { Count = 3, Repeat = new SeenRange(7000, 9000, null), RepeatCount = 2 } }], []);
        var e = EventsOf((await EventAiComposerTests.Composer(tools).Merge(1, [draft], plan)).Single()).Single()!;
        Assert.That(DraftJson.Read<EventAiEvent>(e.ToJsonString()).Params, Is.EqualTo(new long[] { 5, 30, 7000, 9000 }));
    }

    /// <summary>It was seen once, at the beginning of a fight: only the target of the timer is wrong.</summary>
    [Test]
    public async Task ATimerWithAWrongTargetStays()
    {
        var aggro = new EventAiEvent { Id = EventAiEventType.Aggro, Flags = EventAiEventFlags.CombatAction, Actions = [new EventAiAction(EventAiActionType.Cast, [Bolt, 1, 0])] };
        var e = await Corrected(ScriptFaults.Target, new SeenTimes { Count = 1, First = new SeenRange(0, 0, null), FirstCount = 1 }, aggro);
        Assert.That(e.Id, Is.EqualTo(EventAiEventType.Range));
        Assert.That(e.Params, Is.EqualTo(new long[] { 0, 40, 1000, 2000 }));
        Assert.That(e.Actions![0].Params![1], Is.EqualTo(1));
    }

    /// <summary>At 30 % in the script, and once seen at 46 %: the event stays, and nothing waits for a timer.</summary>
    [Test]
    public async Task ALimitOfTheHealthIsOnlyRaised()
    {
        tools.Call(default!, default!).ReturnsForAnyArgs("""{"script": {"events": [{"id": 2, "params": [{"index": 0, "value": 30}], "actions": [{"id": 11, "params": [{"index": 0, "value": 100}]}]}]}}""");
        var e = await CorrectedByTimer(ScriptFaults.Health, new SeenTimes { Count = 3, HighestHealth = 45.6f });
        Assert.That(e.Id, Is.EqualTo(EventAiEventType.Health));
        Assert.That(e.Params, Is.EqualTo(new long[] { 50 }));
    }

    [TestCase(30, 50)]
    [TestCase(20, 20, Description = "another moment")]
    public async Task TheLineOfTheSpellComesWithIt(int limitOfLine, int corrected)
    {
        tools.Call(default!, default!).ReturnsForAnyArgs($$$"""
            {"script": {"events": [
                {"id": 2, "params": [{"index": 0, "value": 30}], "actions": [{"id": 11, "params": [{"index": 0, "value": 100}]}]},
                {"id": 2, "params": [{"index": 0, "value": {{{limitOfLine}}}}], "actions": [{"id": 1, "params": [{"index": 0, "value": 5}]}]}]}}
            """);
        var plan = new MergePlan([new TakenEvent(0, 0, [], "why", ScriptFaults.Health) { Seen = new SeenTimes { Count = 1, HighestHealth = 46 } }], []);
        var draft = new SniffScriptDraft { Tool = ScriptTools.EventAiUpdate, Arguments = new EventAiDraft(1, new EventAiScript([RangeEvent(1000, 2000)])) };
        var line = EventsOf((await EventAiComposerTests.Composer(tools).Merge(1, [draft], plan)).Single())[1]!;
        Assert.That(DraftJson.Read<EventAiEvent>(line.ToJsonString()).Params![0], Is.EqualTo(corrected));
    }

    /// <summary>Nobody saw a fight from its beginning, but the casts came again.</summary>
    [Test]
    public async Task ACastAtTheBeginningWhichComesAgainStartsAtOnce()
    {
        tools.Call(default!, default!).ReturnsForAnyArgs("""{"script": {"events": [{"id": 4, "actions": [{"id": 11, "params": [{"index": 0, "value": 100}]}]}]}}""");
        var e = await CorrectedByTimer(ScriptFaults.Repeat, new SeenTimes { Count = 3, Repeat = new SeenRange(29000, 31000, null), RepeatCount = 2 });
        Assert.That(e.Id, Is.EqualTo(EventAiEventType.TimerInCombat));
        Assert.That(e.Params, Is.EqualTo(new long[] { 0, 0, 29000, 31000 }));
    }

    [Test]
    public async Task APhaseWhichNothingSetsIsTakenAway()
    {
        tools.Call(default!, default!).ReturnsForAnyArgs(OfUser);
        Assert.That((await CorrectedByTimer(ScriptFaults.Moment | ScriptFaults.Phase, null)).PhaseMask, Is.Null);
    }

    private async Task<EventAiEvent> CorrectedByTimer(ScriptFaults faults, SeenTimes? seen)
    {
        var draft = new SniffScriptDraft
        {
            Tool = ScriptTools.EventAiUpdate, Arguments = new EventAiDraft(1, new EventAiScript([new EventAiEvent
            {
                Id = EventAiEventType.TimerInCombat, Flags = EventAiEventFlags.CombatAction | EventAiEventFlags.Repeatable, Params = [5000, 5000, 29000, 31000],
                Actions = [new EventAiAction(EventAiActionType.Cast, [Bolt, 0, 0])]
            }]))
        };
        var plan = new MergePlan([new TakenEvent(0, 0, [], "why", faults) { Seen = seen }], []);
        return DraftJson.Read<EventAiEvent>(EventsOf((await EventAiComposerTests.Composer(tools).Merge(1, [draft], plan)).Single()).Single()!.ToJsonString());
    }

    [Test]
    public async Task OnlyTheWrongTimesAreCorrected()
    {
        var e = await Corrected(ScriptFaults.Repeat);
        Assert.That(e.Params, Is.EqualTo(new long[] { 0, 40, 7000, 9000 }));
        Assert.That(e.Actions![0].Params, Is.EqualTo(new long[] { Bolt, 4, 1312 }));
        Assert.That((e.Chance, (int)e.Flags!), Is.EqualTo((80, 1027)));
    }

    [Test]
    public async Task OnlyTheWrongCastFlagsAreCorrected()
    {
        var e = await Corrected(ScriptFaults.CastFlags);
        Assert.That(e.Params, Is.EqualTo(new long[] { 0, 40, 1000, 2000 }));
        Assert.That(e.Actions![0].Params, Is.EqualTo(new long[] { Bolt, 4, 0 }));
    }

    /// <summary>The sniff has nothing against the range, the draft only doesn't know it.</summary>
    [TestCase(ScriptFaults.Repeat, 9, new long[] { 8, 25, 7000, 9000 })]
    [TestCase(ScriptFaults.Action, 9, new long[] { 8, 25, 3000, 5000 })]
    [TestCase(ScriptFaults.FirstTime, 0, new long[] { 1000, 2000, 7000, 9000 })]
    public async Task ATimerDoesNotTakeAwayTheRange(ScriptFaults faults, int id, long[] parameters)
    {
        const string ofUser = """
            {"script": {"events": [{"id": 9, "flags": 1025, "params": [{"index": 0, "value": 8}, {"index": 1, "value": 25}, {"index": 2, "value": 3000}, {"index": 3, "value": 5000}],
            "actions": [{"id": 11, "params": [{"index": 0, "value": 100}]}]}]}, "fromOpenDocument": false}
            """;
        tools.Call(default!, default!).ReturnsForAnyArgs(ofUser);
        var draft = new SniffScriptDraft
        {
            Tool = ScriptTools.EventAiUpdate, Arguments = new EventAiDraft(1, new EventAiScript([new EventAiEvent
            {
                Id = EventAiEventType.TimerInCombat, Params = [1000, 2000, 7000, 9000], Actions = [new EventAiAction(EventAiActionType.Cast, [Bolt + 1, 1, 0])]
            }]))
        };

        var e = EventsOf((await EventAiComposerTests.Composer(tools).Merge(1, [draft], new MergePlan([new TakenEvent(0, 0, [], "why", faults)], []))).Single()).Single()!;

        var merged = DraftJson.Read<EventAiEvent>(e.ToJsonString());
        Assert.That(((int)merged.Id, merged.Params), Is.EqualTo((id, ScriptParameters.Create(parameters))));
    }

    [Test]
    public async Task TheTargetOfAnotherKindOfEventIsReplaced()
    {
        const string ofUser = """{"script": {"events": [{"id": 2, "flags": 1, "params": [{"index": 0, "value": 50}], "actions": [{"id": 11, "params": [{"index": 0, "value": 100}]}]}]}, "fromOpenDocument": false}""";
        tools.Call(default!, default!).ReturnsForAnyArgs(ofUser);
        var draft = new SniffScriptDraft
        {
            Tool = ScriptTools.EventAiUpdate, Arguments = new EventAiDraft(1, new EventAiScript([new EventAiEvent
            {
                Id = EventAiEventType.FriendlyHealth, Params = [50, 40, 7000, 9000, 1], Actions = [new EventAiAction(EventAiActionType.Cast, [Bolt, (long)EventAiTarget.EventTarget, 0])]
            }]))
        };

        var e = EventsOf((await EventAiComposerTests.Composer(tools).Merge(1, [draft], new MergePlan([new TakenEvent(0, 0, [], "why", ScriptFaults.Repeat)], []))).Single()).Single()!;

        Assert.That(DraftJson.Read<EventAiEvent>(e.ToJsonString()).Actions![0].Params[1], Is.EqualTo((long)EventAiTarget.EventTarget));
    }

    [Test]
    public async Task AWrongMomentIsReplaced()
    {
        var e = await Corrected(ScriptFaults.Moment);
        Assert.That(e.Params, Is.EqualTo(new long[] { 5, 30, 7000, 9000 }));
        Assert.That(e.Actions![0].Params, Is.EqualTo(new long[] { Bolt, 4, 1312 }));
        Assert.That(e.Chance, Is.Null);
    }
}
