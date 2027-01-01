using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using NSubstitute;
using WDE.Common.Database;
using WDE.Common.Services.Mcp;
using WDE.PacketViewer.Extraction;
using WDE.PacketViewer.Extraction.Combat;
using WDE.PacketViewer.Extraction.Drafts;
using WDE.PacketViewer.Extraction.Verification;
using WDE.PacketViewer.Extraction.Drafts.Models;
using WDE.QueryGenerators.Base;

namespace WDE.PacketViewer.Test.Extraction;

public class SmartScriptDraftWriterTests
{
    internal static JObject Json(SniffScriptDraft draft) => JObject.Parse(draft.ToJson().ToJsonString());

    /// <summary>A database without any rows.</summary>
    public class EmptyDatabase : DispatchProxy
    {
        protected override object? Invoke(MethodInfo? method, object?[]? args)
        {
            var type = method!.ReturnType.GetGenericArguments()[0];
            var rows = type.IsGenericType ? Array.CreateInstance(type.GetGenericArguments()[0], 0) : null;
            return typeof(Task).GetMethod(nameof(Task.FromResult))!.MakeGenericMethod(type).Invoke(null, new object?[] { rows });
        }
    }

    private static readonly SmartScriptDraftWriter Writer = new(DispatchProxy.Create<IDatabaseProvider, EmptyDatabase>(), new NoMcpToolCaller(), new WrathSmartScriptDialect());

    /// <summary>The scripts which are open in the editor.</summary>
    private class OpenScripts : IMcpToolCaller
    {
        public Dictionary<uint, string> Events { get; } = new();
        public bool Has(string tool) => tool == "smart_script_get";
        public Task<string> Call(string tool, object arguments, System.Threading.CancellationToken token = default) =>
            Events.TryGetValue((uint)((SmartScriptReference)arguments).EntryOrGuid, out var events) ? Task.FromResult("{\"events\": " + events + "}") : throw new McpNotFoundException("no script");
    }

    [Test]
    public async Task ARandomSpellIsAListOfItsOwn()
    {
        var action = new AmbientAction { Kind = AmbientKind.Spell, Spell = 10, RepeatMin = 1000, RepeatMax = 2000, OrElse = [new AmbientSpell(11, 9, true)] };
        var drafts = await Writer.Ambient(7, [action], new List<string>());
        Assert.That(drafts.Select(d => (int)Json(d)["entryOrGuid"]!), Is.EqualTo(new[] { 700, 701, 7 }));
        Assert.That(Json(drafts[2]).SelectToken("script.events[0].actions[0].params")!.Select(p => (int)p), Is.EqualTo(new[] { 700, 701 }));
    }

    [TestCase(4, 5, "700 701")]
    [TestCase(4, 9, "700 701 701")]
    public async Task OneTimerPlaysTheGesturesOfBoth(int own, int others, string expected)
    {
        var action = new AmbientAction { Kind = AmbientKind.Emotes, Emotes = [1, 6], EmoteTimes = new Dictionary<uint, int> { [1] = own - 1, [6] = 1 }, RepeatMin = 3500, RepeatMax = 6000,
            OrPartner = new EmotePartner(9, new Dictionary<uint, int> { [273] = others }, 1.5f) };
        var drafts = await Writer.Ambient(7, [action], new List<string>());
        Assert.That(string.Join(" ", Json(drafts[2]).SelectToken("script.events[0].actions[0].params")!), Is.EqualTo(expected));
        var gestures = drafts.Take(2).Select(d => Json(d).SelectToken("script.events[0].actions[0]")!).ToList();
        Assert.That(gestures.Select(g => (int)g["id"]!), Is.EqualTo(new[] { 10, 5 }));
        Assert.That((int)gestures[1].SelectToken("source.params[0]")!, Is.EqualTo(9));
    }

    [TestCase(true, "10 0 0 1", 11)]
    [TestCase(false, "10", 19)]
    public async Task ARandomTargetIsOneOfAllAround(bool takesAny, string parameters, int target)
    {
        var action = new AmbientAction { Kind = AmbientKind.Spell, Spell = 10, RepeatMin = 1000, RepeatMax = 2000, TargetEntry = 9, NeedsTarget = true, TakesAnyTarget = takesAny };
        var cast = Json((await Writer.Ambient(7, [action], new List<string>())).Single()).SelectToken("script.events[0].actions[0]")!;
        Assert.That((string.Join(" ", cast["params"]!), (int)cast.SelectToken("target.id")!), Is.EqualTo((parameters, target)));
    }

    [Test]
    public async Task ItGoesToItsTargetBeforeItCasts()
    {
        var action = new AmbientAction { Kind = AmbientKind.Spell, Spell = 10, RepeatMin = 1000, RepeatMax = 2000, TargetEntry = 9, NeedsTarget = true, TargetYards = 12, Approach = new AmbientApproach(9, 12) };
        var steps = Json((await Writer.Ambient(7, [action], new List<string>())).Single()).SelectToken("script.events[0].actions")!;
        Assert.That(steps.Select(s => (int)s["id"]!), Is.EqualTo(new[] { 9997, 69, 9995, 11 }));
        Assert.That((int)steps[1]!.SelectToken("target.params[0]")!, Is.EqualTo(9));
    }

    [TestCase(4500, 32000, 2, Description = "one event would always cast both at once")]
    [TestCase(9000, 9000, 1)]
    public async Task OnlyExactTimersShareAnEvent(int min, int max, int events)
    {
        AmbientAction Of(uint spell) => new() { Kind = AmbientKind.Spell, Spell = spell, RepeatMin = min, RepeatMax = max };
        var drafts = await Writer.Ambient(7, [Of(10), Of(11)], new List<string>());
        Assert.That(Json(drafts.Single()).SelectToken("script.events")!.Count(), Is.EqualTo(events));
    }

    [TestCase("Hello!", CreatureTextType.Say, 11)]
    [TestCase("Hello!", CreatureTextType.Whisper, 54, Description = "a respawn has nobody who could hear it")]
    [TestCase("Hello $n!", CreatureTextType.Say, 54)]
    public async Task ALineForThePlayerAtTheSpawnNeedsTheSummoner(string text, CreatureTextType type, int @event)
    {
        var line = new SceneStep { Kind = SceneStepKind.Talk, Entry = 7, Time = 0, Text = text, ChatType = (int)type };
        var drafts = await Writer.Combat(7, [], [new CombatLine(CombatCast.Spawn, 100, 0, line)], new List<string>());
        Assert.That((int)Json(drafts[^1]).SelectToken("script.events[0].id")!, Is.EqualTo(@event));
    }

    [Test]
    public async Task SpellsOfTheSpawnAndOfSomeDeaths()
    {
        CombatSpell Of(uint spell, CombatCast when, int chance = CombatSpell.Always) => new() { Spell = spell, Cast = when, Target = CombatTarget.Self, Chance = chance };
        var drafts = await Writer.Combat(7, [Of(10, CombatCast.Death, 85), Of(11, CombatCast.Death, 15), Of(12, CombatCast.Spawn)], [], new List<string>());
        Assert.That(string.Join("; ", Json(drafts.Single()).SelectToken("script.events")!.Select(e => $"{e["id"]} {e["chance"]} {e.SelectToken("actions[0].params[0]")}")), Is.EqualTo("11  12; 6 85 10; 6 15 11"));
    }

    [Test]
    public async Task ALineWhichComesLaterThanTheCast()
    {
        var line = new SceneStep { Kind = SceneStepKind.Talk, Entry = 7, Time = 0, Text = "Hatch!" };
        var spell = new CombatSpell { Spell = 10, FirstMin = 1000, FirstMax = 2000, RepeatMin = 9000, RepeatMax = 9000, Later = new LaterLine(new TimeRange(2100, 2200), line) };
        var drafts = await Writer.Combat(7, [spell], [], new List<string>());
        Assert.That(string.Join("; ", Json(drafts[^1]).SelectToken("script.events[0].actions")!.Select(a => $"{a["id"]} {string.Join(" ", a["params"] ?? new JArray())}".Trim())),
            Is.EqualTo("9997 2 0; 11 10 0; 9996 2100 2200; 1"));
    }

    [Test]
    public async Task ALineSomeTimeAfterTheSpawnWaits()
    {
        var line = new SceneStep { Kind = SceneStepKind.Talk, Entry = 7, Time = 0, Text = "A good perch." };
        var drafts = await Writer.Combat(7, [], [new CombatLine(CombatCast.Spawn, 100, 0, line) { After = new TimeRange(2000, 3000) }], new List<string>());
        Assert.That(string.Join("; ", Json(drafts[^1]).SelectToken("script.events[0].actions")!.Select(a => $"{a["id"]} {string.Join(" ", a["params"] ?? new JArray())}".Trim())),
            Is.EqualTo("9997 2 0; 9996 2000 3000; 1"));
    }

    [Test]
    public async Task TheAnswersToAHitAreOneEvent()
    {
        AmbientAction Answer(uint spell, uint hit) => new() { Kind = AmbientKind.Spell, Spell = spell, RepeatMin = 0, RepeatMax = 0, Answers = new SpellAnswer(hit, default) };
        var drafts = await Writer.Ambient(7, [Answer(10, 55), Answer(11, 55), Answer(10, 56)], new List<string>());
        Assert.That(Json(drafts.Single()).SelectToken("script.events")!.Select(e => e["actions"]!.Count()), Is.EqualTo(new[] { 2, 1 }));
    }

    [Test]
    public async Task TheSoundOfAnEmoteIsInItsEvent()
    {
        var drafts = await Writer.Ambient(7, [new AmbientAction { Kind = AmbientKind.Emotes, Emotes = [15], Sound = 50, RepeatMin = 1000, RepeatMax = 2000 }], new List<string>());
        var actions = Json(drafts.Single()).SelectToken("script.events")!.Single()["actions"]!;
        Assert.That(string.Join("; ", actions.Select(a => $"{a["id"]} {a["params"]![0]}")), Is.EqualTo("5 15; 4 50"));
    }

    [Test]
    public async Task WhatComesAtOnceIsOneEvent()
    {
        var both = AmbientKey.Of(10);
        var drafts = await Writer.Ambient(7, [new AmbientAction { Kind = AmbientKind.Spell, Spell = 10, RepeatMin = 1000, RepeatMax = 2000, Together = both },
            new AmbientAction { Kind = AmbientKind.Emotes, Emotes = [15, 4], RepeatMin = 1000, RepeatMax = 2000, Together = both }], new List<string>());
        Assert.That(Json(drafts.Single()).SelectToken("script.events")!.Single()["actions"]!.Count(), Is.EqualTo(2));
    }

    [Test]
    public async Task TheNextStepOfAnAnswerIsInItsList()
    {
        var action = new AmbientAction { Kind = AmbientKind.Spell, Spell = 10, RepeatMin = 0, RepeatMax = 0, Answers = new SpellAnswer(55, new TimeRange(0, 200)), Then = [new AmbientFollower(11, 5500, null, false)] };
        var drafts = await Writer.Ambient(7, [action], new List<string>());
        Assert.That(string.Join("; ", Json(drafts.Single()).SelectToken("script.events[0].actions")!.Select(a => $"{a["id"]} {string.Join(" ", a["params"]!)}")), Is.EqualTo("9997 2 0; 11 10; 9996 5500 5500; 11 11"));
    }

    [TestCase(0, 200, "8 [55]: 11 10")]
    [TestCase(1000, 4000, "8 [55]: 9997 2 0; 9996 1000 4000; 11 10")]
    public async Task AnAnswerIsAnEventOfTheHit(int from, int to, string expected)
    {
        var action = new AmbientAction { Kind = AmbientKind.Spell, Spell = 10, RepeatMin = 0, RepeatMax = 0, Answers = new SpellAnswer(55, new TimeRange(from, to)) };
        var drafts = await Writer.Ambient(7, [action], new List<string>());
        var e = Json(drafts.Single()).SelectToken("script.events[0]")!;
        Assert.That($"{e["id"]} [{string.Join(" ", e["params"]!)}]: {string.Join("; ", e["actions"]!.Select(a => $"{a["id"]} {string.Join(" ", a["params"]!)}"))}", Is.EqualTo(expected));
    }

    [Test]
    public async Task WhoVanishesAfterItsAnswerDespawns()
    {
        var action = new AmbientAction { Kind = AmbientKind.Spell, Spell = 10, RepeatMin = 0, RepeatMax = 0, Answers = new SpellAnswer(55, default), DespawnsAfterMs = 300, Stands = new PoseChange(0, 7) };
        var drafts = await Writer.Ambient(7, [action], new List<string>());
        Assert.That(string.Join("; ", Json(drafts.Single()).SelectToken("script.events[0].actions")!.Select(a => $"{a["id"]} {string.Join(" ", a["params"]!)}")), Is.EqualTo("11 10; 91 7 0; 41 300"));
    }

    [Test]
    public async Task AHitWhichEndsItGivesTheCredit()
    {
        var end = new AmbientAction { Kind = AmbientKind.End, RepeatMin = 0, RepeatMax = 0, Answers = new SpellAnswer(56, default), Credit = 42024, DespawnsAfterMs = 300 };
        var line = new AmbientAction { Kind = AmbientKind.Spell, Spell = 10, RepeatMin = 0, RepeatMax = 0, Answers = new SpellAnswer(55, default) };
        var events = Json((await Writer.Ambient(7, [line, end], new List<string>())).Single()).SelectToken("script.events")!;
        Assert.That(events.Select(e => $"{e["params"]![0]}: {string.Join("; ", e["actions"]!.Select(a => $"{a["id"]} {string.Join(" ", a["params"]!)}"))}"), Is.EqualTo(new[] { "55: 11 10", "56: 33 42024; 41 300" }));
    }

    /// <summary>Whom the action changes is its source: the script tool refuses a target.</summary>
    [Test]
    public async Task WhatACreatureDoesWithItselfHasNoTarget()
    {
        var action = new AmbientAction
        {
            Kind = AmbientKind.Spell, Spell = 10, RepeatMin = 0, RepeatMax = 0, Answers = new SpellAnswer(55, default), DespawnsAfterMs = 300,
            Then = [AmbientFollower.OfAuraEnd(10, 5500)]
        };
        var actions = Json((await Writer.Ambient(7, [action], new List<string>())).Single()).SelectToken("script.events[0].actions")!;
        foreach (var id in new[] { SmartActionType.Despawn, SmartActionType.RemoveAura })
            Assert.That(actions.Single(a => (int)a["id"]! == (int)id)["target"], Is.Null, id.ToString());
    }

    [TestCase(false, "9997 2 0; 11 10; 9996 7500 18000; 28 10")]
    [TestCase(true, "9997 2 0; 11 10; 9996 11000 11000; 28 10; 9996 9000 9000; 5 15", Description = "the emote would come at another time")]
    public async Task AnAuraEndsAtARandomTime(bool hasEmote, string expected)
    {
        var end = AmbientFollower.OfAuraEnd(10, 11000, new TimeRange(7500, 18000));
        var action = new AmbientAction { Kind = AmbientKind.Spell, Spell = 10, RepeatMin = 30000, RepeatMax = 40000, Then = hasEmote ? [end, AmbientFollower.OfEmote(15, 20000)] : [end] };
        var actions = Json((await Writer.Ambient(7, [action], new List<string>())).Single()).SelectToken("script.events[0].actions")!;
        Assert.That(string.Join("; ", actions.Select(a => $"{a["id"]} {string.Join(" ", a["params"]!)}")), Is.EqualTo(expected));
    }

    private static IEnumerable<TestCaseData> LongWays()
    {
        yield return new TestCaseData(new WrathSmartScriptDialect(), "38 1 1 9997 5 53 | 40 1 100 9997 5 | 40 3 100 9997 5 | 58 4 100 9997 5 9996 5").SetName("LongWayOnTrinity");
        yield return new TestCaseData(new MasterSmartScriptDialect(), "38 1 1 9997 5 53 | 40 1 100 9997 5 | 40 3 100 9997 5 | 58 4 100 9997 5 9996 5").SetName("LongWayOnTrinityMaster");
        yield return new TestCaseData(new AzerothSmartScriptDialect(), "38 1 1 9997 5 48 232 | 108 1 100 9997 5 | 108 3 100 9997 5 | 109 0 100 9997 5 9996 5 48").SetName("LongWayOnAzerothCore");
    }

    /// <summary>A fight on the way delays what comes then as well: it waits for the points, not for the time.</summary>
    [TestCaseSource(nameof(LongWays))]
    public async Task WhatHappensOnALongWayWaitsForItsPoints(ISmartScriptDialect dialect, string script)
    {
        static SceneStep Step(long time) => new() { Kind = SceneStepKind.Emote, Entry = 1, Time = time, Id = 5 };
        // 100 yd in 20 s
        SceneStep way = new()
        {
            Kind = SceneStepKind.Move, Entry = 1, Time = 0, MovesMs = 20000, Runs = true, Position = [50, 50, 0],
            Route = new SceneRoute(new ScenePosition(0, 0, 0), [new ScenePosition(40, 0, 0), new ScenePosition(50, 0, 0), new ScenePosition(50, 50, 0)], 25, 7, false)
        };
        var writer = new SmartScriptDraftWriter(DispatchProxy.Create<IDatabaseProvider, EmptyDatabase>(), new NoMcpToolCaller(), dialect);
        var drafts = await writer.Scene(1, [Step(0), way, Step(4000), Step(10000), Step(20000), Step(23000)], null, null, []);
        var events = Json(drafts[^1]).SelectToken("script.events")!;
        Assert.That(string.Join(" | ", events.Select(e => $"{e["id"]} {string.Join(" ", e["params"]!.Take(2))} {string.Join(" ", e["actions"]!.Select(a => a["id"]))}")), Is.EqualTo(script));
    }

    /// <summary>Who acts only when the main actor is at the end of its way is started there, and not with a long timer.</summary>
    [TestCase(20500, "38 1 1 9997 5 53 | 58 3 100 9997 45 5", "38 1 1 9997 9996 5")]
    [TestCase(5000, "38 1 1 9997 45 5 53 | 58 3 100 9997 5", "38 1 1 9997 9996 5", Description = "it acts during the way")]
    public async Task TheOthersStartAtTheEndOfTheWay(int otherActs, string ofMain, string ofOther)
    {
        SceneStep Step(uint entry, long time) => new() { Kind = SceneStepKind.Emote, Entry = entry, Time = time, Id = 5 };
        SceneStep way = new()
        {
            Kind = SceneStepKind.Move, Entry = 1, Time = 0, MovesMs = 20000, Runs = true, Position = [50, 50, 0],
            Route = new SceneRoute(new ScenePosition(0, 0, 0), [new ScenePosition(40, 0, 0), new ScenePosition(50, 0, 0), new ScenePosition(50, 50, 0)], 25, 7, false)
        };
        var writer = new SmartScriptDraftWriter(DispatchProxy.Create<IDatabaseProvider, EmptyDatabase>(), new NoMcpToolCaller(), new WrathSmartScriptDialect());
        List<SceneStep> steps = [Step(1, 0), way, Step(1, 20000), Step(2, otherActs)];
        var drafts = await writer.Scene(1, [.. steps.OrderBy(s => s.Time)], null, null, []);
        var scripts = drafts.Select(Json).Where(d => d.SelectToken("script.events") != null)
            .ToDictionary(d => (int)d["entryOrGuid"]!, d => string.Join(" | ", d.SelectToken("script.events")!.Select(e => $"{e["id"]} {string.Join(" ", e["params"]!.Take(2))} {string.Join(" ", e["actions"]!.Select(a => a["id"]))}")));
        Assert.That(scripts[1], Is.EqualTo(ofMain));
        Assert.That(scripts[2], Is.EqualTo(ofOther));
    }

    /// <summary>The server would look for a way on the ground between the points.</summary>
    [TestCase(true, IWaypointPathHeader.ExactSplinePath)]
    [TestCase(false, null)]
    public void AFlightHasTheFlagForIt(bool flies, int? flags)
    {
        var route = new SceneRoute(new ScenePosition(0, 0, 0), [new ScenePosition(50, 0, 0), new ScenePosition(50, 50, 0)], 25, 7, flies);
        Assert.That((int?)Json(new MasterSmartScriptDialect().DraftPath(700, route, true)[0]).SelectToken("$..Flags"), Is.EqualTo(flags));
    }

    private static IEnumerable<TestCaseData> Speeds()
    {
        yield return new TestCaseData(new WrathSmartScriptDialect(), 12f, "59 1; 136 1 12 0; 69 1").SetName("SpeedOnTrinity");
        yield return new TestCaseData(new AzerothSmartScriptDialect(), 12f, "59 1; 136 1 1 7; 69 1").SetName("SpeedOnAzerothCore");
        yield return new TestCaseData(new WrathSmartScriptDialect(), 7.3f, "59 1; 69 1").SetName("UsualSpeed");
    }

    /// <summary>The template says 7 yards per second.</summary>
    [TestCaseSource(nameof(Speeds))]
    public async Task AMoveWithAnotherSpeedSetsIt(ISmartScriptDialect dialect, float speed, string script)
    {
        SceneStep move = new()
        {
            Kind = SceneStepKind.Move, Entry = 1, Time = 0, MovesMs = 5000, Runs = true, Position = [50, 0, 0], Distance = 50,
            StraightWay = new SceneRoute(new ScenePosition(0, 0, 0), [new ScenePosition(50, 0, 0)], 0, speed, false)
        };
        var writer = new SmartScriptDraftWriter(DispatchProxy.Create<IDatabaseProvider, EmptyDatabase>(), new NoMcpToolCaller(), dialect);
        var actions = Json((await writer.Scene(1, [move], null, null, []))[^1]).SelectToken("script.events[0].actions")!;
        Assert.That(string.Join("; ", actions.Where(a => (int)a["id"]! is 59 or 69 or 136).Select(a => $"{a["id"]} {string.Join(" ", a["params"]!.Take((int)a["id"]! == 136 ? 3 : 1))}")), Is.EqualTo(script));
        if (speed > 10)
            Assert.That(dialect.SpeedOf(dialect.SetSpeed(true, speed).Params), Is.EqualTo(speed).Within(0.3f));
    }

    /// <summary>The events of the points have no invoker.</summary>
    [Test]
    public async Task TheStartOfAnEscortRemembersThePlayer([Values(SceneStepKind.CompleteQuest, SceneStepKind.Emote)] SceneStepKind atEnd)
    {
        SceneStep way = new()
        {
            Kind = SceneStepKind.Move, Entry = 1, Time = 0, MovesMs = 20000, Position = [50, 50, 0],
            Route = new SceneRoute(new ScenePosition(0, 0, 0), [new ScenePosition(50, 0, 0), new ScenePosition(50, 50, 0)], 25, 2.5f, false)
        };
        var trigger = new SceneTrigger { Kind = SceneTriggerKind.QuestAccept, Id = 12688, Entry = 1, TimeMs = 0, Description = "" };
        var drafts = await Writer.Scene(1, [way, new SceneStep { Kind = atEnd, Entry = 1, Time = 20000, Id = 12688, TargetsPlayer = true }], null, trigger, []);
        var actions = Json(drafts[^1]).SelectToken("script.events")!.SelectMany(e => e["actions"]!).Select(a => $"{a["id"]} {a["params"]![0]} {a.SelectToken("source.id")} {a.SelectToken("target.id")}").ToList();
        Assert.That(actions[1], atEnd == SceneStepKind.CompleteQuest ? Is.EqualTo("64 1 1 7") : Does.StartWith("53 "));
        Assert.That(actions[^1], Is.EqualTo(atEnd == SceneStepKind.CompleteQuest ? "15 12688 12 " : "5 12688 1 "));
    }

    /// <summary>TrinityCore master has no action 15 any more.</summary>
    [TestCase(true, "152 12688  7")]
    [TestCase(false, "15 12688 7 ")]
    public async Task EachCoreCompletesAQuestInItsOwnWay(bool isMaster, string expected)
    {
        var writer = new SmartScriptDraftWriter(DispatchProxy.Create<IDatabaseProvider, EmptyDatabase>(), new NoMcpToolCaller(), isMaster ? new MasterSmartScriptDialect() : new WrathSmartScriptDialect());
        var trigger = new SceneTrigger { Kind = SceneTriggerKind.QuestAccept, Id = 12688, Entry = 1, TimeMs = 0, Description = "" };
        var steps = new SceneStep[] { new() { Kind = SceneStepKind.Emote, Entry = 1, Time = 1000, Id = 1 }, new() { Kind = SceneStepKind.CompleteQuest, Entry = 1, Time = 5000, Id = 12688, TargetsPlayer = true } };
        var last = Json((await writer.Scene(1, steps, null, trigger, []))[^1]).SelectToken("script.events")!.SelectMany(e => e["actions"]!).Last();
        Assert.That($"{last["id"]} {last["params"]![0]} {last.SelectToken("source.id")} {last.SelectToken("target.id")}", Is.EqualTo(expected));
    }

    /// <summary>The place is only the one of this play, and the reader of the scripts knows the action again.</summary>
    [Test]
    public async Task WhoComesToThePlayerNeedsNoPlace()
    {
        var trigger = new SceneTrigger { Kind = SceneTriggerKind.QuestAccept, Id = 12688, Entry = 1, TimeMs = 0, Description = "" };
        var drafts = await Writer.Scene(1, [new SceneStep { Kind = SceneStepKind.Move, Entry = 1, Time = 0, Position = [50, 60, 7], ToPlayer = true }], null, trigger, []);
        var go = Json(drafts[^1]).SelectTokens("script.events[*].actions[*]").Single(a => (int)a["id"]! == (int)SmartActionType.MoveToPosition);
        Assert.That(((int)go.SelectToken("target.id")!, go.SelectToken("target.x")), Is.EqualTo(((int)SmartTargetType.Invoker, (object?)null)));

        var scene = (await new SmartScriptSceneReader(DispatchProxy.Create<IDatabaseProvider, EmptyDatabase>(), new NoMcpToolCaller(), new WrathSmartScriptDialect()).Read(new SceneScripts(null, null, ScriptDrafts.Of(drafts)), new SceneContent(1, [1], [])))[0];
        Assert.That(scene.Steps.Single(s => s.Kind == SceneStepKind.Move).ToPlayer, Is.True);
    }

    /// <summary>Each spawn goes to the thing which is close to it, and does there what it does when it arrives.</summary>
    [Test]
    public async Task WhoGoesToAThingWaitsUntilItIsThere()
    {
        var pile = new SceneGoal(new SpellTargetEntry(SpellTargetKind.GameObject, 175784), 1, false);
        SceneStep[] steps =
        [
            new() { Kind = SceneStepKind.Move, Entry = 1, Time = 0, MovesMs = 5000, Position = [50, 60, 7], Goal = pile, Runs = true },
            new() { Kind = SceneStepKind.EmoteState, Entry = 1, Time = 0 },
            new() { Kind = SceneStepKind.Turn, Entry = 1, Time = 5100, Goal = pile, Orientation = 2 },
            new() { Kind = SceneStepKind.Emote, Entry = 1, Time = 7600, Id = 16 },
            new() { Kind = SceneStepKind.Move, Entry = 1, Time = 9600, MovesMs = 3000, Position = [0, 0, 0], ToHome = true },
            new() { Kind = SceneStepKind.Emote, Entry = 1, Time = 12600, Id = 1 }
        ];
        var trigger = new SceneTrigger { Kind = SceneTriggerKind.QuestAccept, Id = 12688, Entry = 1, TimeMs = 0, Description = "" };
        var drafts = await Writer.Scene(1, steps, null, trigger, []);
        var events = Json(drafts[^1]).SelectToken("script.events")!.ToList();
        var ids = events.Select(e => e["actions"]!.Select(a => (SmartActionType)(int)a["id"]!).Where(id => id != SmartActionType.BeginInlineActionList)).ToList();
        Assert.That(ids[0], Is.EqualTo(new[]
        {
            SmartActionType.SetEmoteState, SmartActionType.SetRun, SmartActionType.MoveToPosition, SmartActionType.AfterMovement, SmartActionType.SetOrientation,
            SmartActionType.After, SmartActionType.Emote, SmartActionType.After, SmartActionType.SetRun, SmartActionType.Evade
        }));
        Assert.That(((int)events[1]["id"]!, ids[1]), Is.EqualTo(((int)SmartEventType.ReachedHome, new[] { SmartActionType.Emote })));
        Assert.That(Json(drafts[^1]).SelectTokens("script.events[0].actions[*].target.id").Select(id => (int)id), Has.Exactly(2).EqualTo((int)SmartTargetType.ClosestGameObject));

        var scene = (await new SmartScriptSceneReader(DispatchProxy.Create<IDatabaseProvider, EmptyDatabase>(), new NoMcpToolCaller(), new WrathSmartScriptDialect())
            .Read(new SceneScripts(null, null, ScriptDrafts.Of(drafts)), new SceneContent(1, [1], []) { Steps = steps }))[0];
        Assert.That(scene.Steps.Select(s => (s.Kind, s.Goal, s.ToHome, s.Time.Min)), Is.EquivalentTo(new[]
        {
            (SceneStepKind.EmoteState, null, false, 0L), (SceneStepKind.Move, pile.Target, false, 0L), (SceneStepKind.Turn, pile.Target, false, 5000L), (SceneStepKind.Emote, null, false, 7500L),
            (SceneStepKind.Move, (SpellTargetEntry?)null, true, 9500L), (SceneStepKind.Emote, null, false, 12500L)
        }));
    }

    /// <summary>The hit and the end of each rest start the same work.</summary>
    [Test]
    public async Task WhoRestsAtHomeWorksAgainAndAgain()
    {
        var pile = new SceneGoal(new SpellTargetEntry(SpellTargetKind.GameObject, 175784), 1, false);
        SceneStep[] steps =
        [
            new() { Kind = SceneStepKind.RemoveAura, Entry = 1, Time = 0, Id = 17743 },
            new() { Kind = SceneStepKind.Move, Entry = 1, Time = 0, MovesMs = 5000, Position = [50, 60, 7], Goal = pile, Runs = true },
            new() { Kind = SceneStepKind.Emote, Entry = 1, Time = 7500, Id = 16 },
            new() { Kind = SceneStepKind.Move, Entry = 1, Time = 9500, MovesMs = 3000, Position = [0, 0, 0], ToHome = true },
            new() { Kind = SceneStepKind.Cast, Entry = 1, Time = 12500, Id = 17743, TargetsSelf = true, Rest = new SceneRest(17743, 120000, 900, 5) }
        ];
        var trigger = new SceneTrigger { Kind = SceneTriggerKind.UseItem, Id = 19938, HitsMainActor = true, TimeMs = 0, Description = "" };
        var drafts = await Writer.Scene(1, steps, null, trigger, []);
        var events = Json(drafts[^1]).SelectToken("script.events")!.Select(e => $"{(SmartEventType)(int)e["id"]!}: {string.Join(", ", e["actions"]!.Select(a => (SmartActionType)(int)a["id"]!))}").ToList();
        Assert.That(events, Is.EqualTo(new[]
        {
            "SpellHit: RemoveAura, RemoveTimedEvent, SetRun, SetData",
            "DataSet: BeginInlineActionList, MoveToPosition, AfterMovement, After, Emote, After, SetRun, Evade",
            "ReachedHome: Cast, CreateTimedEvent", "Respawn: Cast, CreateTimedEvent", "TimedEventTriggered: SetRun, SetData"
        }));
        var condition = Json(drafts[^1]).SelectToken("script.events[0].conditions[0]")!;
        Assert.That(((int)condition["type"]!, (int)condition["target"]!, (int)condition["value1"]!), Is.EqualTo((1, 1, 17743)));
        var timers = Json(drafts[^1]).SelectTokens("script.events[*].actions[*]").Where(a => (SmartActionType)(int)a["id"]! is SmartActionType.CreateTimedEvent or SmartActionType.RemoveTimedEvent).ToList();
        Assert.That(timers.Select(a => a["source"]), Has.Exactly(3).Null, "nobody does them, and the script tool refuses a source");

        var scene = (await new SmartScriptSceneReader(DispatchProxy.Create<IDatabaseProvider, EmptyDatabase>(), new NoMcpToolCaller(), new WrathSmartScriptDialect())
            .Read(new SceneScripts(null, null, ScriptDrafts.Of(drafts)), new SceneContent(1, [1], []) { Steps = steps })).First(s => s.Name.EndsWith("event 0"));
        Assert.That(scene.Steps.Select(s => (s.Kind, s.Time.Min)), Is.EquivalentTo(new[]
        {
            (SceneStepKind.RemoveAura, 0L), (SceneStepKind.Move, 0L), (SceneStepKind.Emote, 7500L), (SceneStepKind.Move, 9500L), (SceneStepKind.Cast, 12500L)
        }));
    }

    /// <summary>The item is used on corpses, and the lists of a dead creature never run.</summary>
    [TestCase(0, "Cast, CallKilledMonster")]
    [TestCase(3000, "BeginInlineActionList, Cast, After, CallKilledMonster")]
    public async Task AnAnswerAtOnceNeedsNoList(long pause, string expected)
    {
        SceneStep[] steps =
        [
            new() { Kind = SceneStepKind.Cast, Entry = 1, Time = 0, Id = 74176, TargetsSelf = true },
            new() { Kind = SceneStepKind.KillCredit, Entry = 1, Time = pause, Id = 39702, TargetsPlayer = true }
        ];
        var trigger = new SceneTrigger { Kind = SceneTriggerKind.UseItem, Id = 74175, HitsMainActor = true, TimeMs = 0, Description = "" };
        var drafts = await Writer.Scene(1, steps, null, trigger, []);
        var actions = Json(drafts[^1]).SelectToken("script.events[0].actions")!.Select(a => (SmartActionType)(int)a["id"]!);
        Assert.That(string.Join(", ", actions), Is.EqualTo(expected));
    }

    /// <summary>The script gets the balloon: the cores give its credit to the player inside, but it hears no whisper.</summary>
    [TestCase(false, SmartTargetType.Invoker, SmartTargetType.Invoker)]
    [TestCase(true, SmartTargetType.Invoker, SmartTargetType.ClosestPlayer)]
    public async Task OnlyCreditsGoToTheVehicleOfThePlayer(bool isOfVehicle, SmartTargetType credited, SmartTargetType castOn)
    {
        SceneStep[] steps =
        [
            new() { Kind = SceneStepKind.KillCredit, Entry = 1, Time = 0, Id = 38576, TargetsPlayer = true },
            new() { Kind = SceneStepKind.Cast, Entry = 1, Time = 2000, Id = 100, TargetsPlayer = true }
        ];
        var trigger = new SceneTrigger { Kind = SceneTriggerKind.UseItem, Id = 72337, HitsMainActor = true, IsOfVehicle = isOfVehicle, TimeMs = 0, Description = "" };
        var actions = Json((await Writer.Scene(1, steps, null, trigger, []))[^1]).SelectToken("script.events[0].actions")!;
        SmartTargetType Of(SmartActionType type, string whose) => (SmartTargetType)(int)actions.First(a => (SmartActionType)(int)a["id"]! == type)[whose]!["id"]!;
        Assert.That((Of(SmartActionType.CallKilledMonster, "source"), Of(SmartActionType.Cast, "target")), Is.EqualTo((credited, castOn)));
    }

    [Test]
    public async Task SummonStartsWhenItIsThere()
    {
        var steps = new List<SceneStep>
        {
            new() { Kind = SceneStepKind.StandState, Entry = 1, Actor = "a", Time = 0, Id = 1, Previous = 8 },
            new() { Kind = SceneStepKind.Summon, Entry = 1, Actor = "a", Time = 3000, Id = 2, SummonedActor = "b", Position = new float[] { 1, 2, 3 } },
            new() { Kind = SceneStepKind.EmoteState, Entry = 2, Actor = "b", Time = 4000, Id = 69 }
        };
        SceneBuilder.NumberActors(steps, new[] { "a", "b" }, 1);
        var drafts = await Writer.Scene(1, steps, null, null, new List<string>());
        string Actions(int draft) => string.Join("; ", Json(drafts[draft]).SelectToken("script.events[0].actions")!
            .Select(a => $"{a["id"]} {string.Join(" ", a["params"]!)}"));

        Assert.That(Actions(0), Is.EqualTo("9997 2 0; 91 8 0; 90 1 0; 9996 3000 3000; 12 2 1 300000; 45 1 1"));
        Assert.That(Actions(1), Is.EqualTo("9997 2 0; 9996 1000 1000; 17 69"));
    }

    [Test]
    public async Task WhoIsTeleportedDoesNotWalk()
    {
        SceneStep[] steps = [new() { Kind = SceneStepKind.Teleport, Entry = 1, Actor = "a", Time = 0, Id = 571, Position = [1, 2, 3], Orientation = 1.5f }];
        var action = Json((await Writer.Scene(1, steps, null, null, new List<string>()))[0]).SelectToken("script.events[0].actions")!.Last!;
        Assert.That($"{action["id"]} {action["params"]![0]} {action["source"]!["id"]} {action["source"]!["x"]} {action["source"]!["y"]} {action["source"]!["z"]} {action["source"]!["o"]}", Is.EqualTo("62 571 1 1 2 3 1.5"));
    }

    [Test]
    public async Task SecondSceneHasItsOwnSignalsAndTexts()
    {
        var open = new OpenScripts();
        // it has two scenes, says 0 and 1, and makes another one say 7
        open.Events[2] = """
            [{"id": 38, "params": [{"name": "Id", "value": 1}, {"name": "Value", "value": 2}], "actions": [
                {"id": 1, "params": [{"name": "Group", "value": 1}], "source": {"id": 1}}, {"id": 1, "params": [{"name": "Group", "value": 7}], "source": {"id": 19}}]},
             {"id": 38, "params": [{"value": 5}, {"value": 9}], "actions": []}]
            """;
        SceneStep Say(uint entry) => new() { Kind = SceneStepKind.Talk, Entry = entry, Time = 0, Text = "a" };

        var writer = new SmartScriptDraftWriter(DispatchProxy.Create<IDatabaseProvider, EmptyDatabase>(), open, new WrathSmartScriptDialect());
        var notes = new List<string>();
        var drafts = (await writer.Scene(1, new[] { Say(1), Say(2) }, null, null, notes)).Select(d => Json(d)).ToList();

        Assert.That(drafts[0].SelectTokens("$..GroupID").Select(g => (int)g), Is.EqualTo(new[] { 0, 2 }));
        Assert.That(drafts.Skip(1).Select(d => (int)d.SelectToken("script.events[0].params[1]")!), Is.EqualTo(new[] { 3, 3 }));
        Assert.That((int)drafts[1].SelectToken("$..actions[?(@.id == 45)].params[1]")!, Is.EqualTo(3), "the main one starts the other with the same signal");
        Assert.That((int)drafts[2].SelectToken("$..actions[?(@.id == 1)].params[0]")!, Is.EqualTo(2));
        Assert.That(notes, Has.Some.Contains("data set 1 3"));
    }

    [Test]
    public async Task VariantsHeardLaterGetTheNextIds()
    {
        SceneStep Say(long time, string text, params string[] others) => new() { Kind = SceneStepKind.Talk, Entry = 1, Time = time, Text = text, Others = [.. others.Select(text => new SpokenLine(text))] };

        var drafts = await Writer.Scene(1, new[] { Say(0, "a", "b"), Say(1000, "other"), Say(2000, "a", "c", "b") }, null, null, new List<string>());

        var texts = Json(drafts.Single(d => d.Tool == "table_change")).SelectTokens("$..GroupID").Select(t => t.Parent!.Parent!)
            .Select(r => ((int)r["GroupID"]!, (int)r["ID"]!, (string)r["Text"]!));
        Assert.That(texts, Is.EqualTo(new[] { (0, 0, "a"), (0, 1, "b"), (1, 0, "other"), (0, 2, "c") }));
    }

    [TestCase(SceneTriggerKind.GossipSelect, 7)]
    [TestCase(SceneTriggerKind.Spawn, 21)]
    public async Task SpellForThePlayerGoesToTheOneWhoStartedTheScene(SceneTriggerKind kind, int target)
    {
        var cast = new SceneStep { Kind = SceneStepKind.Cast, Entry = 1, Time = 0, Id = 5, TargetsPlayer = true };
        var trigger = new SceneTrigger { Kind = kind, Id = 3, Entry = 1, TimeMs = 0, Description = "" };

        var drafts = await Writer.Scene(1, new[] { cast }, null, trigger, new List<string>());

        Assert.That((int)Json(drafts.Single()).SelectToken("$..actions[1].target.id")!, Is.EqualTo(target));
    }

    [TestCase(false, SmartEventType.JustSummoned)]
    [TestCase(true, SmartEventType.Respawn, Description = "nobody summons what the database spawns")]
    public async Task ASpawnOfTheDatabaseRespawns(bool isInDatabase, SmartEventType expected)
    {
        var line = new SceneStep { Kind = SceneStepKind.Talk, Entry = 1, Time = 0, Text = "Hello." };
        var trigger = new SceneTrigger { Kind = SceneTriggerKind.Spawn, Id = 0, Entry = 1, TimeMs = 0, Description = "", IsOfDatabaseSpawn = isInDatabase };
        var notes = new List<string>();

        var drafts = await Writer.Scene(1, new[] { line }, null, trigger, notes);

        Assert.That((int)Json(drafts.Last()).SelectToken("$..events[0].id")!, Is.EqualTo((int)expected));
        Assert.That(notes.Exists(n => n.Contains("only for summons")), Is.Not.EqualTo(isInDatabase));
    }

    [TestCase(SceneTriggerKind.GossipSelect, "Hello, $n.", 1, Description = "the player is the invoker")]
    [TestCase(SceneTriggerKind.Spawn, "Hello, $n.", 21)]
    [TestCase(SceneTriggerKind.Spawn, "Hello.", 1)]
    public async Task ALineWithTheNameOfThePlayerNeedsOne(SceneTriggerKind kind, string text, int source)
    {
        var say = new SceneStep { Kind = SceneStepKind.Talk, Entry = 1, Time = 0, Text = text };
        var trigger = new SceneTrigger { Kind = kind, Id = 3, Entry = 1, TimeMs = 0, Description = "" };

        var drafts = await Writer.Scene(1, new[] { say }, null, trigger, new List<string>());

        var talk = Json(drafts[^1]).SelectTokens("$..actions[?(@.id == 1)]").Single();
        Assert.That(((int?)talk.SelectToken("source.id") ?? 1, (int?)talk.SelectToken("params[2]")), Is.EqualTo((source, source == 1 ? null : (int?)1)));
    }

    [Test]
    public async Task WhoGivesUpMustNotDieBefore()
    {
        var trigger = new SceneTrigger { Kind = SceneTriggerKind.LowHealth, Id = 0, Entry = 1, HealthPct = 1, TimeMs = 0, Description = "" };
        var drafts = await Writer.Scene(1, new[] { new SceneStep { Kind = SceneStepKind.Faction, Entry = 1, Time = 0, Id = 35 } }, null, trigger, new List<string>());
        Assert.That(string.Join("; ", Json(drafts.Single()).SelectToken("script.events")!.Select(e => $"{e["id"]} {e["actions"]!.Last!["id"]}")), Is.EqualTo("11 42; 2 2"));
    }

    [Test]
    public async Task AllEnemiesGetTheCreditOfWhoGivesUpBeforeTheFightEnds()
    {
        var trigger = new SceneTrigger { Kind = SceneTriggerKind.LowHealth, Id = 0, Entry = 1, HealthPct = 1, TimeMs = 0, Description = "" };
        var drafts = await Writer.Scene(1, [new SceneStep { Kind = SceneStepKind.Faction, Entry = 1, Time = 0, Id = 35 }, new SceneStep { Kind = SceneStepKind.KillCredit, Entry = 1, Time = 0, Id = 1 }],
            null, trigger, new List<string>());
        Assert.That(Json(drafts.Single()).SelectToken("script.events")!.Last!["actions"]!.Select(a => $"{a["id"]} of {a.SelectToken("source.id")}"),
            Is.EqualTo(new[] { "9997 of ", "33 of 24", "27 of 1", "2 of 1" }));
    }

    [Test]
    public async Task WhoIsHitBecomesAnotherCreature()
    {
        var trigger = new SceneTrigger { Kind = SceneTriggerKind.UseItem, Id = 78348, Entry = 1, HitsMainActor = true, TimeMs = 0, Description = "" };
        var drafts = await Writer.Scene(1, [new SceneStep { Kind = SceneStepKind.UpdateTemplate, Entry = 1, Time = 0, Id = 42034 }], null, trigger, new List<string>());
        var e = Json(drafts.Single()).SelectToken("script.events[0]")!;
        Assert.That($"{e["id"]} {e["params"]![0]}: {string.Join("; ", e["actions"]!.Select(a => $"{a["id"]} {a["params"]![0]}"))}", Is.EqualTo("8 78348: 36 42034"));
    }

    [Test]
    public async Task VoiceIsAPartOfTheNewText()
    {
        var say = new SceneStep { Kind = SceneStepKind.Talk, Entry = 1, Time = 0, Text = "a", Voice = 5, Others = [new SpokenLine("b"), new SpokenLine("c", 3, 6)] };

        var drafts = await Writer.Scene(1, new[] { say }, null, null, new List<string>());

        var texts = Json(drafts.Single(d => d.Tool == "table_change")).SelectTokens("$..Sound").Select(s => (int)s);
        Assert.That(texts, Is.EqualTo(new[] { 5, 0, 6 }));
        Assert.That(Json(drafts.Single(d => d.Tool != "table_change")).SelectTokens("$..actions[*].id").Select(s => (int)s), Is.EqualTo(new[] { 9997, 1 }));
    }

    [Test]
    public async Task EveryLineOfARandomGroupLeadsToIt()
    {
        SceneStep Say(long time, string text, params SpokenLine[] others) => new() { Kind = SceneStepKind.Talk, Entry = 1, Time = time, Text = text, Others = [.. others] };

        var drafts = await Writer.Scene(1, [Say(0, "a", new SpokenLine("b")), Say(1000, "b"), Say(2000, "c")], null, null, new List<string>());

        var texts = Json(drafts.Single(d => d.Tool == "table_change")).SelectTokens("$..rows[*]").GroupBy(r => (int)r["GroupID"]!, r => (string)r["Text"]!);
        Assert.That(texts.Select(g => (g.Key, string.Concat(g))), Is.EqualTo(new[] { (0, "ab"), (1, "c") }));
        var said = Json(drafts.Single(d => d.Tool != "table_change")).SelectTokens("$..actions[?(@.id == 1)]").Select(a => (int?)a.SelectToken("params[0]") ?? 0);
        Assert.That(said, Is.EqualTo(new[] { 0, 0, 1 }));
    }

    /// <summary>On a ship the places are offsets from it.</summary>
    [TestCase(false, 0)]
    [TestCase(true, 1)]
    public async Task WhoIsOnAShipGoesToAPlaceOfIt(bool onTransport, int flag)
    {
        var move = new SceneStep { Kind = SceneStepKind.Move, Entry = 1, Time = 0, Position = [-29, 0.5f, 9.6f], MovesMs = 2766, OnTransport = onTransport };
        var drafts = await Writer.Scene(1, [move], null, null, []);
        var parameters = Json(drafts.Single()).SelectToken("$..actions[?(@.id == 69)].params")!;
        Assert.That((int?)parameters.ElementAtOrDefault(1) ?? 0, Is.EqualTo(flag));
        Assert.That(SceneNotes.OfTransports([move]).Count(), Is.EqualTo(flag));
    }

    /// <summary>Who wrote the texts gave each line a group of its own.</summary>
    [TestCase(1, true)]
    [TestCase(0, false)]
    public async Task RandomLinesOfSeveralGroupsAreTold(byte secondGroup, bool isTold)
    {
        var database = Substitute.For<IDatabaseProvider>();
        database.GetCreatureTextsByEntryAsync(1).Returns([new AbstractCreatureText { GroupId = 0, Id = 0, Text = "a" }, new AbstractCreatureText { GroupId = secondGroup, Id = 1, Text = "b" }]);
        var notes = new List<string>();
        var say = new SceneStep { Kind = SceneStepKind.Talk, Entry = 1, Time = 0, Text = "a" };
        say.AddOthers([new SpokenLine("b"), new SpokenLine("a"), new SpokenLine("b")]);
        Assert.That(say.OtherTexts, Is.EqualTo(new[] { "b" }));
        await new SmartScriptDraftWriter(database, new NoMcpToolCaller(), new WrathSmartScriptDialect()).Scene(1, [say], null, null, notes);
        Assert.That(notes.Exists(n => n.Contains("in groups of their own: 1.")), Is.EqualTo(isTold));
    }

    [Test]
    public async Task ActorsOfOneEntryHaveTheirOwnParts()
    {
        SceneStep Emote(long time, uint entry, string actor, uint id) => new() { Kind = SceneStepKind.Emote, Entry = entry, Actor = actor, Time = time, Id = id };
        var steps = new[] { Emote(0, 1, "boss", 10), Emote(100, 2, "b", 20), Emote(200, 2, "a", 21), Emote(300, 2, "b", 22) };
        var same = SceneBuilder.NumberActors(steps, new[] { "boss", "a", "b" }, 1);
        Assert.That(same.Select(s => (s.Actor, s.Number)), Is.EqualTo(new[] { ("a", 1), ("b", 2) }), "in the order of the actors");
        foreach (var step in steps.Where(s => s.Actor == "b"))
            step.SpawnGuid = 777;

        var drafts = (await Writer.Scene(1, steps, null, null, new List<string>())).Select(d => Json(d)).ToList();

        // the main one starts each with its number: the spawn when it is known, else the closest
        var starts = drafts[0].SelectTokens("$..actions[?(@.id == 45)]").Select(a => ((int)a["params"]![1]!, (int)a["source"]!["id"]!, (int)a["source"]!["params"]![0]!));
        Assert.That(starts, Is.EqualTo(new[] { (1, 19, 2), (2, 10, 777) }));
        var parts = drafts[1].SelectTokens("script.events[*]").Select(e => ((int)e["params"]![1]!, string.Join(" ", e.SelectTokens("$..actions[?(@.id == 5)].params[0]"))));
        Assert.That(parts, Is.EqualTo(new[] { (1, "21"), (2, "20 22") }));
    }

    [Test]
    public async Task ActorsOfTheMainEntryAreStartedByTheMainOne()
    {
        SceneStep Emote(long time, string actor) => new() { Kind = SceneStepKind.Emote, Entry = 1, Actor = actor, Time = time, Id = 5 };
        var steps = new[] { Emote(0, "other"), Emote(100, "main") };
        SceneBuilder.NumberActors(steps, new[] { "main", "other" }, 1);
        Assert.That(steps.Select(s => s.Number), Is.EqualTo(new[] { 2, 1 }));

        var script = Json((await Writer.Scene(1, steps, new SceneRepeat(5000, 6000), null, new List<string>())).Single());

        Assert.That(script.SelectTokens("script.events[*].id").Select(i => (int)i), Is.EqualTo(new[] { 1, 38 }));
        Assert.That(script.SelectTokens("script.events[1].params[*]").Select(i => (int)i), Is.EqualTo(new[] { 1, 2 }));
    }

    [Test]
    public void OnlySpellsOfTheSameHealthAreOneEvent()
    {
        CombatSpell Cast(uint spell, CombatCast when) => new() { Spell = spell, Cast = when, HealthPct = 30, FirstMin = 0, FirstMax = 9000, RepeatMin = 9000, RepeatMax = 20000 };

        var script = Json(Writer.Combat(1, new[] { Cast(10, CombatCast.LowHealth), Cast(20, CombatCast.Timed), Cast(11, CombatCast.LowHealth), Cast(21, CombatCast.Timed) }, System.Array.Empty<CombatLine>(), new List<string>()).Result.Single());

        Assert.That(script.SelectTokens("script.events[*]").Select(e => string.Join(" ", e["actions"]!.Select(a => a["params"]![0]))), Is.EqualTo(new[] { "10 11", "20", "21" }));
    }

    [Test]
    public void WhatIsCastOnceIsNotRepeatedAtOnce()
    {
        var script = Json(Writer.Combat(1, new[]
        {
            new CombatSpell { Spell = 10, Cast = CombatCast.LowHealth, Target = CombatTarget.Self, HealthPct = 30 },
            new CombatSpell { Spell = 11, Cast = CombatCast.HurtFriend, Target = CombatTarget.Friend, HealthPct = 50, RepeatMin = 9000, RepeatMax = 12000 }
        }, System.Array.Empty<CombatLine>(), new List<string>()).Result.Single());

        Assert.That(script.SelectTokens("script.events[*]").Select(e => $"{e["id"]} {e["flags"]} {string.Join(" ", e["params"]!)}"), Is.EqualTo(new[] { "2 1 0 30 0 0", "74 0 0 50 9000 12000 40" }));
    }
    [Test]
    public void CoresHaveTheirOwnEventOfAHurtFriend()
    {
        var database = DispatchProxy.Create<IDatabaseProvider, EmptyDatabase>();
        string Event(SmartScriptDraftWriter writer) => string.Join(" ", Json(writer.Combat(1, new[]
        {
            new CombatSpell { Spell = 11, Cast = CombatCast.HurtFriend, Target = CombatTarget.Friend, HealthPct = 50, RepeatMin = 9000, RepeatMax = 12000 }
        }, System.Array.Empty<CombatLine>(), new List<string>()).Result.Single()).SelectToken("script.events[0].params")!);

        Assert.That(Event(new SmartScriptDraftWriter(database, new NoMcpToolCaller(), new CataSmartScriptDialect())), Is.EqualTo("0 50 40 9000 12000"));
        Assert.That(Event(new SmartScriptDraftWriter(database, new NoMcpToolCaller(), new AzerothSmartScriptDialect())), Is.EqualTo("0 0 9000 12000 50 40"));
    }

    /// <summary>The owner of what the player did summons the main actor.</summary>
    [TestCase(SceneTriggerKind.UseGameObject, 9u, true, null, "GameObject 9: 64")]
    [TestCase(SceneTriggerKind.GossipSelect, 9u, false, null, "Creature 9: 62")]
    [TestCase(SceneTriggerKind.GossipSelect, 1u, false, null, "Creature 1: 62 54")]
    [TestCase(SceneTriggerKind.AreaTrigger, null, false, null, "AreaTrigger 4: 46")]
    [TestCase(SceneTriggerKind.UseItem, null, false, 33u, null, Description = "the event of a spell has no SmartScript")]
    public async Task WhatThePlayerDidSummonsTheActor(SceneTriggerKind kind, uint? owner, bool isGameObject, uint? sent, string? expected)
    {
        var cause = new SceneTrigger { Kind = kind, Id = 4, Entry = owner, IsGameObject = isGameObject, TimeMs = 0, Description = "" };
        var summon = new SceneStep { Kind = SceneStepKind.Summon, Entry = 9, Id = 1, Time = 1000, Position = [1, 2, 3] };
        var trigger = new SceneTrigger { Kind = SceneTriggerKind.Spawn, Id = 0, Entry = 1, TimeMs = 1000, Description = "", Summon = new SceneSummon(cause, sent, summon) };
        var notes = new List<string>();
        var drafts = await Writer.Scene(1, [new SceneStep { Kind = SceneStepKind.Emote, Entry = 1, Time = 0, Id = 5 }], null, trigger, notes);
        Assert.That(notes, Has.One.Contains("a script has to do it"));
        var scripts = drafts.Select(d => $"{Json(d)["scriptType"]} {Json(d)["entryOrGuid"]}: {string.Join(" ", Json(d).SelectTokens("script.events[*].id"))}").ToList();
        Assert.That(scripts, expected == null ? Has.Count.EqualTo(1) : Has.One.EqualTo(expected));
    }

    /// <summary>TrinityCore master runs a SmartScript for the event which a spell sends.</summary>
    [Test]
    public async Task TheScriptOfAnEventSummonsTheActor()
    {
        var cause = new SceneTrigger { Kind = SceneTriggerKind.UseItem, Id = 83851, TimeMs = 0, Description = "" };
        var summon = new SceneStep { Kind = SceneStepKind.Summon, Entry = 0, Id = 1, Time = 0, Position = [1, 2, 3] };
        var trigger = new SceneTrigger { Kind = SceneTriggerKind.Spawn, Id = 0, Entry = 1, TimeMs = 0, Description = "", Summon = new SceneSummon(cause, 25897, summon) };
        var writer = new SmartScriptDraftWriter(Substitute.For<IDatabaseProvider>(), new NoMcpToolCaller(), new MasterSmartScriptDialect());
        var drafts = await writer.Scene(1, [new SceneStep { Kind = SceneStepKind.Emote, Entry = 1, Time = 0, Id = 5 }], null, trigger, []);
        var script = drafts.Select(Json).Single(d => $"{d["scriptType"]}" == "Event");
        Assert.That($"{script["entryOrGuid"]}: {script.SelectToken("script.events[0].id")} {script.SelectToken("script.events[0].actions[0].id")}", Is.EqualTo("25897: 87 12"));
    }

    /// <summary>The option makes the player cast the spell which summons the main actor.</summary>
    [Test]
    public async Task TheOptionLetsThePlayerSummonTheActor()
    {
        var cause = new SceneTrigger { Kind = SceneTriggerKind.GossipSelect, Id = 4, Option = 1, Entry = 9, TimeMs = 0, Description = "", ClosesGossip = true };
        var cast = new SceneStep { Kind = SceneStepKind.PlayerCast, Entry = 9, Id = 82852, Time = 0, TargetsPlayer = true };
        var trigger = new SceneTrigger { Kind = SceneTriggerKind.Spawn, Id = 0, Entry = 1, TimeMs = 0, Description = "", SummonedByPlayer = true, Summon = new SceneSummon(cause, null, cast) };
        var notes = new List<string>();
        var drafts = await Writer.Scene(1, [new SceneStep { Kind = SceneStepKind.Emote, Entry = 1, Time = 0, Id = 5 }], null, trigger, notes);
        var script = drafts.Select(Json).Single(d => $"{d["entryOrGuid"]}" == "9");
        Assert.That(string.Join(" ", script.SelectTokens("script.events[0].actions[*].id")), Is.EqualTo("72 86"));
        Assert.That(notes, Has.None.Contains("a script has to do it"));
    }

    /// <summary>Everybody can walk there: without the condition each one starts the scene.</summary>
    [TestCase(SceneTriggerKind.AreaTrigger, null, 28176u, "9 28176")]
    [TestCase(SceneTriggerKind.AreaTrigger, null, null, "")]
    [TestCase(SceneTriggerKind.TextEmote, 1u, 28176u, "9 28176")]
    [TestCase(SceneTriggerKind.QuestAccept, 1u, 28176u, "", Description = "who accepts a quest has it")]
    public async Task OnlyPlayersWithTheQuestStartTheScene(SceneTriggerKind kind, uint? owner, uint? quest, string expected)
    {
        var trigger = new SceneTrigger { Kind = kind, Id = 6470, Entry = owner, Quest = quest, TimeMs = 0, Description = "" };
        var notes = new List<string>();
        var drafts = await Writer.Scene(1, [new SceneStep { Kind = SceneStepKind.Emote, Entry = 1, Time = 0, Id = 5 }], null, trigger, notes);
        Assert.That(string.Join(" ", drafts.Select(Json).SelectMany(d => d.SelectTokens("script.events[*].conditions[*]")).Select(c => $"{c["type"]} {c["value1"]}")), Is.EqualTo(expected));
        Assert.That(notes.Exists(n => n.Contains("only for a player who has it")), Is.EqualTo(expected != ""));
    }

    /// <summary>The first thing is to close the window of the player, whoever the scene is about.</summary>
    [TestCase(1u, true, "9997 72:7 5:1")]
    [TestCase(9u, true, "72:7 45:19")]
    [TestCase(1u, false, "9997 5:1")]
    public async Task TheWindowOfTheGossipIsClosed(uint speaker, bool closes, string expected)
    {
        var trigger = new SceneTrigger { Kind = SceneTriggerKind.GossipSelect, Id = 4, Entry = speaker, TimeMs = 0, Description = "", ClosesGossip = closes };
        var drafts = await Writer.Scene(1, [new SceneStep { Kind = SceneStepKind.Emote, Entry = 1, Time = 0, Id = 5 }], null, trigger, []);
        var script = drafts.Select(Json).Single(d => (uint)d["entryOrGuid"]! == speaker);
        Assert.That(string.Join(" ", script.SelectTokens("script.events[0].actions[*]").Select(a => $"{a["id"]}{(a.SelectToken("source.id") is { } source ? $":{source}" : "")}")), Is.EqualTo(expected));
    }
}
