using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using WDE.Common.Database;
using WDE.Common.Services.Mcp;
using WDE.PacketViewer.Extraction;
using WDE.PacketViewer.Extraction.Combat;
using WDE.PacketViewer.Extraction.Drafts;
using WDE.PacketViewer.Extraction.Verification;
using WDE.PacketViewer.Extraction.Drafts.Models;
using WDE.QueryGenerators.Base;

namespace WDE.PacketViewer.Test.Extraction;

public class MangosScriptDraftWriterTests
{
    public class NoRows : DispatchProxy
    {
        protected override object Invoke(MethodInfo? method, object?[]? args) => Task.FromResult<IDatabaseSelectResult>(EmptyDatabaseSelectResult.Instance);
    }

    private class OpenRelays : IMcpToolCaller
    {
        public Dictionary<long, string> Rows { get; } = new();
        public bool Has(string tool) => tool == "dbscript_get";
        public Task<string> Call(string tool, object arguments, CancellationToken token = default) =>
            Rows.TryGetValue(((DbScriptReference)arguments).Id, out var rows) ? Task.FromResult("{\"rows\": " + rows + "}") : throw new McpNotFoundException("no script");
    }

    private static MangosScriptDraftWriter Writer(IMcpToolCaller tools) =>
        new(DispatchProxy.Create<IDatabaseProvider, SmartScriptDraftWriterTests.EmptyDatabase>(), DispatchProxy.Create<IMySqlExecutor, NoRows>(), tools);

    private static JObject Json(SniffScriptDraft draft) => SmartScriptDraftWriterTests.Json(draft);

    private static string Events(SniffScriptDraft draft) => string.Join("; ", Json(draft).SelectTokens("script.events[*]").Select(e =>
        $"{e["id"]} {e["flags"] ?? 0} [{Values(e["params"])}] {string.Join(", ", e["actions"]!.Select(a => $"{a["id"]}({Values(a["params"])})"))}"));
    private static string Values(JToken? parameters) => string.Join(" ", parameters?.Select(p => p["value"]) ?? Enumerable.Empty<JToken?>());

    [Test]
    public async Task RelaysCastOnAnotherCreature()
    {
        AmbientAction Cast(uint spell, bool needsTarget) => new() { Kind = AmbientKind.Spell, Spell = spell, TargetEntry = 9, NeedsTarget = needsTarget, RepeatMin = 1000, RepeatMax = 2000 };

        var drafts = await Writer(new OpenRelays()).Ambient(7, new[] { Cast(10, true), Cast(11, false), Cast(12, true) }, new List<string>());

        Assert.That(drafts.Select(d => d.Tool), Is.EqualTo(new[] { "dbscript_update", "dbscript_update", "eventai_update" }));
        Assert.That(drafts.Take(2).Select(d => (long)Json(d)["id"]!), Is.EqualTo(new[] { 700, 701 }));
        Assert.That((int)Json(drafts[1]).SelectToken("rows[0].params[0].value")!, Is.EqualTo(12));
        Assert.That(Events(drafts[2]), Is.EqualTo("1 1 [1000 2000 1000 2000] 53(700 0); 1 1 [1000 2000 1000 2000] 11(11 0 0); 1 1 [1000 2000 1000 2000] 53(701 0)"));
    }

    [Test]
    public async Task TheSecondPartOfASceneHasItsOwnIds()
    {
        static Task<IReadOnlyList<SniffScriptDraft>> Part(IReadOnlyList<SniffScriptDraft>? before) => Writer(new OpenRelays()).Scene(7, [new SceneStep
        {
            Kind = SceneStepKind.Move, Entry = 7, Time = 0, Position = [20, 0, 0], Route = new SceneRoute(new(0, 0, 0), [new(10, 10, 0), new(20, 0, 0)], 10, 2.5f, false)
        }, new SceneStep { Kind = SceneStepKind.Emote, Entry = 7, Time = 90000, Id = 1 }], null, null, [], before);
        static IEnumerable<(DbScriptTable, long)> IdsOf(IReadOnlyList<SniffScriptDraft> drafts) => ScriptDrafts.Of(drafts).Of<DbScriptDraft>("dbscript_update").Select(d => (d.Type, d.Id));

        var first = await Part(null);
        var second = await Part(first);

        Assert.That(IdsOf(first), Does.Contain((DbScriptTable.Relay, 700L)));
        Assert.That(IdsOf(second), Does.Contain((DbScriptTable.Relay, 701L)));
        Assert.That(IdsOf(first).Intersect(IdsOf(second)), Is.Empty);
        static IEnumerable<long> PathsOf(IReadOnlyList<SniffScriptDraft> drafts) => ScriptDrafts.Of(drafts).RowsOf<MangosWaypointRow>(MangosWaypointRow.Table).Select(r => r.PathId).Distinct();
        Assert.That((PathsOf(first), PathsOf(second)), Is.EqualTo((new[] { 700L }, new[] { 701L })).Using<IEnumerable<long>>((a, b) => a.SequenceEqual(b)));
    }

    [TestCase(42024u, "8 1 [56 -1 0 0] 33(42024 6), 41(300)")]
    [TestCase(null, "8 1 [56 -1 0 0] 41(300)")]
    public async Task AHitWhichEndsItGivesTheCredit(uint? credit, string expected)
    {
        var end = new AmbientAction { Kind = AmbientKind.End, RepeatMin = 0, RepeatMax = 0, Answers = new SpellAnswer(56, default), Credit = credit, DespawnsAfterMs = 300 };
        Assert.That(Events((await Writer(new OpenRelays()).Ambient(7, [end], new List<string>())).Single()), Is.EqualTo(expected));
    }

    [Test]
    public async Task ACreditComesBetweenTheCastAndTheDespawn()
    {
        var action = new AmbientAction { Kind = AmbientKind.Spell, Spell = 10, RepeatMin = 0, RepeatMax = 0, Answers = new SpellAnswer(55, default), DespawnsAfterMs = 500, Credit = 42 };
        var script = Json((await Writer(new OpenRelays()).Ambient(7, [action], new List<string>())).Single());
        Assert.That(script.SelectToken("script.events[0].actions")!.Select(a => (EventAiActionType)(int)a["id"]!),
            Is.EqualTo(new[] { EventAiActionType.Cast, EventAiActionType.KillCredit, EventAiActionType.Despawn }));
    }

    /// <summary>One action has room for three.</summary>
    [Test]
    public async Task ManyEmotesAreSeveralActionsOfWhichOneIsDone()
    {
        var times = new Dictionary<uint, int> { [1] = 8, [15] = 4, [11] = 2, [5] = 2 };
        var action = new AmbientAction { Kind = AmbientKind.Emotes, Emotes = [1, 15, 11, 5], EmoteTimes = times, RepeatMin = 2000, RepeatMax = 5000 };
        var draft = (await Writer(new OpenRelays()).Ambient(7, [action], new List<string>())).Single();
        Assert.That(Events(draft), Is.EqualTo("1 33 [2000 5000 2000 5000] 10(1 1 1), 10(1 1 15), 10(15 11 5)"));
        var read = new EventAiEvent
        {
            Id = EventAiEventType.TimerOutOfCombat, Flags = EventAiEventFlags.Repeatable | EventAiEventFlags.RandomAction,
            Actions = [new EventAiAction(EventAiActionType.RandomEmote, [1, 1, 15]), new EventAiAction(EventAiActionType.Emote, [11])]
        };
        Assert.That(EventAiScriptReader.EmotesOfAny(read), Is.EqualTo(new uint[] { 1, 15, 11 }));
        Assert.That(EventAiScriptReader.EmotesOfAny(read with { Flags = EventAiEventFlags.Repeatable }), Is.Null, "it plays all of them");
    }

    [Test]
    public async Task TheAnswersToAHitAreOneEvent()
    {
        AmbientAction Answer(uint spell, uint hit) => new() { Kind = AmbientKind.Spell, Spell = spell, RepeatMin = 0, RepeatMax = 0, Answers = new SpellAnswer(hit, default) };
        var drafts = await Writer(new OpenRelays()).Ambient(7, [Answer(10, 55), Answer(11, 55), Answer(10, 56)], new List<string>());
        Assert.That(Json(drafts.Single()).SelectToken("script.events")!.Select(e => e["actions"]!.Count()), Is.EqualTo(new[] { 2, 1 }));
    }

    [Test]
    public async Task WhoVanishesAfterItsAnswerDespawns()
    {
        var action = new AmbientAction { Kind = AmbientKind.Spell, Spell = 10, RepeatMin = 0, RepeatMax = 0, Answers = new SpellAnswer(55, default), DespawnsAfterMs = 300, Stands = new PoseChange(8, 0) };
        var drafts = await Writer(new OpenRelays()).Ambient(7, [action], new List<string>());
        var actions = Json(drafts.Single()).SelectToken("script.events")!.Single()["actions"]!;
        Assert.That(string.Join("; ", actions.Select(a => $"{a["id"]} {a["params"]![0]!["value"]}")), Is.EqualTo("11 10; 47 8; 41 300"));
    }

    [Test]
    public async Task TheSoundOfAnEmoteIsInItsEvent()
    {
        var drafts = await Writer(new OpenRelays()).Ambient(7, [new AmbientAction { Kind = AmbientKind.Emotes, Emotes = [15], Sound = 50, RepeatMin = 1000, RepeatMax = 2000 }], new List<string>());
        var actions = Json(drafts.Single()).SelectToken("script.events")!.Single()["actions"]!;
        Assert.That(string.Join("; ", actions.Select(a => $"{a["id"]} {a["params"]![0]!["value"]}")), Is.EqualTo("5 15; 4 50"));
    }

    [Test]
    public async Task WhatComesAtOnceIsOneEvent()
    {
        var both = AmbientKey.Of(10);
        var drafts = await Writer(new OpenRelays()).Ambient(7, [new AmbientAction { Kind = AmbientKind.Spell, Spell = 10, RepeatMin = 1000, RepeatMax = 2000, Together = both },
            new AmbientAction { Kind = AmbientKind.Emotes, Emotes = [15], RepeatMin = 1000, RepeatMax = 2000, Together = both }], new List<string>());
        var e = Json(drafts.Single()).SelectToken("script.events")!.Single();
        Assert.That(e["actions"]!.Count(), Is.EqualTo(2));
        Assert.That((long)e["flags"]! & (long)EventAiEventFlags.RandomAction, Is.Zero, "it does all of them");
    }

    [Test]
    public async Task ARandomSpellIsOneOfTheActions()
    {
        var action = new AmbientAction { Kind = AmbientKind.Spell, Spell = 10, RepeatMin = 1000, RepeatMax = 2000, OrElse = [new AmbientSpell(11, 9, true)] };
        var drafts = await Writer(new OpenRelays()).Ambient(7, [action], new List<string>());
        Assert.That(drafts.Select(d => d.Tool), Is.EqualTo(new[] { "dbscript_update", "eventai_update" }));
        Assert.That(Events(drafts[1]), Is.EqualTo("1 33 [1000 2000 1000 2000] 11(10 0 0), 53(700 0)"));
    }

    [TestCase(0, 200, false, "8 1 [55 -1 0 0] 11(10 0 0)")]
    [TestCase(0, 200, true, "8 1 [55 -1 0 0] 11(10 6 0)")]
    [TestCase(1000, 4000, false, "8 1 [55 -1 0 0] 53(700 0)")]
    public async Task AnAnswerIsAnEventOfTheHit(int from, int to, bool isOnCaster, string expected)
    {
        var action = new AmbientAction { Kind = AmbientKind.Spell, Spell = 10, RepeatMin = 0, RepeatMax = 0, Answers = new SpellAnswer(55, new TimeRange(from, to), isOnCaster) };
        var drafts = await Writer(new OpenRelays()).Ambient(7, [action], new List<string>());
        Assert.That(Events(drafts[^1]), Is.EqualTo(expected));
        if (drafts.Count > 1)
            Assert.That((int)Json(drafts[0]).SelectToken("rows[0].milliseconds")!, Is.EqualTo(2500));
    }

    [Test]
    public async Task SpellsAfterAnotherOneAreInItsRelay()
    {
        var action = new AmbientAction { Kind = AmbientKind.Spell, Spell = 10, RepeatMin = 1000, RepeatMax = 2000, Then = [new AmbientFollower(11, 500, null, false), new AmbientFollower(12, 5000, 9, true)] };
        var drafts = await Writer(new OpenRelays()).Ambient(7, [action], new List<string>());
        Assert.That(string.Join("; ", Json(drafts[0])["rows"]!.Select(r => r["milliseconds"] is { } wait ? $"{wait}" : $"{r["target"]} {r.SelectToken("params[0].value")}")), Is.EqualTo("OriginalSource 10; 500; OriginalSource 11; 4500; Buddy 12"));
        Assert.That(Events(drafts[1]), Is.EqualTo("1 1 [1000 2000 1000 2000] 53(700 0)"));
    }

    [Test]
    public async Task AnEmoteAfterASpellIsInItsRelay()
    {
        var action = new AmbientAction { Kind = AmbientKind.Spell, Spell = 10, RepeatMin = 1000, RepeatMax = 2000, Then = [AmbientFollower.OfEmote(15, 4800)] };
        var drafts = await Writer(new OpenRelays()).Ambient(7, [action], new List<string>());
        Assert.That(string.Join("; ", Json(drafts[0])["rows"]!.Select(r => r["milliseconds"] is { } wait ? $"{wait}" : $"{r["command"]} {r.SelectToken("params[0].value")}")),
            Is.EqualTo($"{(int)DbScriptCommand.Cast} 10; 4800; {(int)DbScriptCommand.Emote} 15"));
    }

    [Test]
    public async Task TheRelayOfASpellKnowsWhoCastIt()
    {
        var trigger = new SceneTrigger { Kind = SceneTriggerKind.UseItem, Id = 3, HitsMainActor = true, TimeMs = 0, Description = "" };
        var drafts = await Writer(new OpenRelays()).Scene(7, [new SceneStep { Kind = SceneStepKind.Emote, Entry = 7, Time = 0, Id = 5 }], null, trigger, new List<string>());
        Assert.That(Events(drafts[^1]), Is.EqualTo("8 1 [3 -1 0 0] 53(700 6)"));
        // the player is the source of the relay
        Assert.That(Json(drafts[0]).SelectToken("rows[0].source")!.ToString(), Is.EqualTo("OriginalTarget"));
        Assert.That(Json(drafts[0]).SelectToken("rows[0].target")!.ToString(), Is.EqualTo("OriginalSource"));
    }

    [Test]
    public async Task WhoGivesUpMustNotDieBefore()
    {
        var trigger = new SceneTrigger { Kind = SceneTriggerKind.LowHealth, Id = 0, Entry = 7, HealthPct = 1, TimeMs = 0, Description = "" };
        var drafts = await Writer(new OpenRelays()).Scene(7, [new SceneStep { Kind = SceneStepKind.Emote, Entry = 7, Time = 0, Id = 5 }], null, trigger, new List<string>());
        Assert.That(Events(drafts[^1]), Is.EqualTo("11 0 [] 42(1); 2 0 [1 0] 53(700 1), 24(1)"));
        Assert.That(Json(drafts[0]).SelectToken("rows[0].source")!.ToString(), Is.EqualTo("OriginalTarget"));
    }

    [Test]
    public async Task TheEventGivesTheCreditOfWhoGivesUp()
    {
        var trigger = new SceneTrigger { Kind = SceneTriggerKind.LowHealth, Id = 0, Entry = 7, HealthPct = 5, TimeMs = 0, Description = "" };
        List<SceneStep> steps = [new() { Kind = SceneStepKind.Emote, Entry = 7, Time = 0, Id = 5 }, new() { Kind = SceneStepKind.KillCredit, Entry = 7, Time = 0, Id = 70 }];
        var drafts = await Writer(new OpenRelays()).Scene(7, steps, null, trigger, new List<string>());
        Assert.That(Events(drafts[^1]), Is.EqualTo("11 0 [] 42(1); 2 0 [5 0] 33(70 1), 53(700 1), 24(1)"));
        Assert.That(Json(drafts[0])["rows"]!.Count(), Is.EqualTo(1));
    }

    [Test]
    public async Task AnotherActorGoesOnWhenTheSourceLeaves()
    {
        static SceneStep Step(uint entry, long time, SceneStepKind kind) => new() { Kind = kind, Entry = entry, Time = time, Id = 5 };
        var drafts = await Writer(new OpenRelays()).Scene(7,
            [Step(7, 0, SceneStepKind.Emote), Step(9, 1000, SceneStepKind.Emote), Step(7, 2000, SceneStepKind.Despawn), Step(8, 3000, SceneStepKind.Emote), Step(9, 4000, SceneStepKind.Emote)], null, null, new List<string>());

        Assert.That(drafts.Select(d => (long)Json(d)["id"]!), Is.EqualTo(new[] { 700, 701 }));
        static string Rows(SniffScriptDraft draft) => string.Join("; ", Json(draft)["rows"]!.Select(r => r["milliseconds"] is { } wait ? $"{wait}" : $"{r["command"]} {r["source"]} {r["buddy"]?["entry"]}".TrimEnd()));
        // 9 was there before, 8 was not
        Assert.That(Rows(drafts[0]), Is.EqualTo("1 OriginalSource; 1000; 1 Buddy 9; 1000; 45 Buddy 9; 18 OriginalSource"));
        Assert.That(Rows(drafts[1]), Is.EqualTo("1000; 1 Buddy 8; 1000; 1 OriginalSource"));
    }

    /// <summary>A row has only one buddy.</summary>
    [Test]
    public async Task ACastOfAnotherActorOnAThirdOneIsARelayOfTheCaster()
    {
        static SceneStep Step(uint entry, long time, SceneStepKind kind, uint? target = null) => new() { Kind = kind, Entry = entry, Time = time, Id = 5, TargetEntry = target };
        var notes = new List<string>();
        var drafts = await Writer(new OpenRelays()).Scene(7, [Step(7, 0, SceneStepKind.Emote), Step(8, 0, SceneStepKind.Cast, 9), Step(8, 0, SceneStepKind.Cast, 7)], null, null, notes);
        static string Rows(SniffScriptDraft draft) => string.Join("; ", Json(draft)["rows"]!.Select(r => $"{r["command"]} {r["source"]} {r["target"]} {r["buddy"]?["entry"]}".TrimEnd()));
        Assert.That(drafts.Select(d => (long)Json(d)["id"]!), Is.EqualTo(new[] { 701, 700 }));
        Assert.That(Rows(drafts[0]), Is.EqualTo("15 OriginalSource Buddy 9"));
        Assert.That(Rows(drafts[1]), Is.EqualTo("1 OriginalSource OriginalTarget; 45 Buddy OriginalTarget 8; 15 Buddy OriginalSource 8"));
        Assert.That(notes, Has.None.Contains("fix the target"));
    }

    [Test]
    public async Task WhoIsNotThereYetGetsNoRelay()
    {
        static SceneStep Step(uint entry, long time, SceneStepKind kind, long? appeared = null) => new() { Kind = kind, Entry = entry, Time = time, Id = 5, AppearedAt = appeared };
        var notes = new List<string>();
        var drafts = await Writer(new OpenRelays()).Scene(7, [Step(7, 0, SceneStepKind.Emote), Step(7, 2000, SceneStepKind.Despawn), Step(8, 9000, SceneStepKind.Emote, 6000)], null, null, notes);
        static string Rows(SniffScriptDraft draft) => string.Join("; ", Json(draft)["rows"]!.Select(r => $"{r["milliseconds"] ?? r["command"]}"));
        Assert.That(drafts.Select(Rows), Is.EqualTo(new[] { "1; 2000; 18", "3000; 1" }));
        Assert.That(notes, Has.Some.Contains("comes 4 s later"));
    }

    /// <summary>A fight on the way delays what comes then as well.</summary>
    [Test]
    public async Task WhatHappensOnALongWayIsInTheScriptsOfItsPoints()
    {
        static SceneStep Step(long time, uint entry = 7) => new() { Kind = SceneStepKind.Emote, Entry = entry, Time = time, Id = 5 };
        // 100 yd in 20 s
        SceneStep way = new()
        {
            Kind = SceneStepKind.Move, Entry = 7, Time = 1000, MovesMs = 20000, Runs = true, Position = [50, 50, 0],
            Route = new SceneRoute(new ScenePosition(0, 0, 0), [new ScenePosition(50, 0, 0), new ScenePosition(50, 50, 0)], 25, 5, false)
        };
        static string Rows(SniffScriptDraft draft) => string.Join("; ", Json(draft)["rows"]!.Select(r => r["ScriptId"] != null ? $"{r["PositionX"]} {r["PositionY"]} {r["ScriptId"]}" : $"{r["milliseconds"] ?? r["command"]}"));

        var drafts = await Writer(new OpenRelays()).Scene(7, [Step(0), way, Step(6000), Step(11000), Step(21000), Step(24000)], null, null, []);
        Assert.That(drafts.Select(Rows), Is.EqualTo(new[]
        {
            "25 0 700; 50 0 701; 50 50 702", // the first one is a new point
            "1; 1000; 21; 20", "1", "1", "1; 3000; 1; 21"
        }));

        // what others do then does not need a point of its own
        drafts = await Writer(new OpenRelays()).Scene(7, [Step(0), way, Step(8000, 8), Step(10000, 8), Step(22000, 8)], null, null, []);
        Assert.That(drafts.Select(Rows), Is.EqualTo(new[] { "35 0 700; 50 0 0; 50 50 701", "1; 1000; 21; 20", "1; 2000; 1", "21; 1000; 1" }));
    }

    [TestCase(0, 35)]
    [TestCase(30, 25, Description = "the enemy can step back and is still in reach")]
    [TestCase(100, 35)]
    public async Task ACasterStandsInReach(int reach, int distance)
    {
        var draft = (await Writer(new OpenRelays()).Combat(7, [new CombatSpell { Spell = 1, Cast = CombatCast.Range, RangeMax = 30, RepeatMin = 2000, RepeatMax = 3000, IsMainSpell = true, Reach = reach }],
            [], [])).Single();
        Assert.That(Events(draft), Does.StartWith($"11 0 [] 57(2 {distance});"));
    }

    [Test]
    public async Task CombatEvents()
    {
        var draft = (await Writer(new OpenRelays()).Combat(7, new[]
        {
            new CombatSpell { Spell = 1, Cast = CombatCast.Range, RangeMax = 40, RepeatMin = 2000, RepeatMax = 3000, IsMainSpell = true },
            new CombatSpell { Spell = 2, Cast = CombatCast.LowHealth, Target = CombatTarget.Self, HealthPct = 30 },
            new CombatSpell { Spell = 3, Cast = CombatCast.HurtFriend, Target = CombatTarget.Friend, HealthPct = 60, RepeatMin = 9000, RepeatMax = 12000 },
            new CombatSpell { Spell = 4, Cast = CombatCast.FriendWithoutBuff, Target = CombatTarget.Friend, RepeatMin = 9000, RepeatMax = 12000 }
        }, System.Array.Empty<CombatLine>(), new List<string>())).Single();

        Assert.That(Events(draft), Is.EqualTo("11 0 [] 57(2 35); 9 1025 [0 40 2000 3000] 11(1 1 256); 2 1024 [30 0 0 0] 11(2 0 0); " +
                                              "14 1025 [40 40 9000 12000 1] 11(3 12 0); 16 1025 [4 40 9000 12000] 11(4 12 0)"));
    }

    private static async Task<long> RelayOfNewScene(params (long id, string rows)[] open)
    {
        var tools = new OpenRelays();
        foreach (var (id, rows) in open)
            tools.Rows[id] = rows;
        var writer = Writer(tools);
        var step = new SceneStep { Kind = SceneStepKind.Emote, Entry = 7, Time = 0, Id = 5 };
        var drafts = await writer.Scene(7, new[] { step }, null, null, new List<string>());
        return (long)Json(drafts.Single())["id"]!;
    }

    public class OneText : SmartScriptDraftWriterTests.EmptyDatabase
    {
        protected override object? Invoke(MethodInfo? method, object?[]? args)
        {
            if (method!.Name != nameof(IDatabaseProvider.GetBroadcastTextsByTextAsync) || (string)args![0]! != "Die!")
                return base.Invoke(method, args);
            var text = NSubstitute.Substitute.For<IBroadcastText>();
            NSubstitute.SubstituteExtensions.Returns(text.Id, 5u);
            return Task.FromResult<IReadOnlyList<IBroadcastText>>(new[] { text });
        }
    }

    [Test]
    public async Task SpeaksAgainAndAgain()
    {
        var line = new CombatLine(CombatCast.Timed, 100, 0, new SceneStep { Kind = SceneStepKind.Talk, Entry = 7, Time = 0, Text = "Die!" }) { Timer = new LineTimer([8000], [17000, 17000, 17000]) };
        var writer = new MangosScriptDraftWriter(DispatchProxy.Create<IDatabaseProvider, OneText>(), DispatchProxy.Create<IMySqlExecutor, NoRows>(), new OpenRelays());
        Assert.That(Events((await writer.Combat(7, [], [line], new List<string>())).Single()), Is.EqualTo("0 1 [6000 10000 17000 17000] 1(5)"));
    }

    [Test]
    public async Task SpeaksInFights()
    {
        CombatLine Line(CombatCast when, int chance, string? text, int health = 0, params string[] others) =>
            new(when, chance, health, new SceneStep { Kind = SceneStepKind.Talk, Entry = 7, Time = 0, Text = text, Others = [.. others.Select(other => new SpokenLine(other))] });
        var writer = new MangosScriptDraftWriter(DispatchProxy.Create<IDatabaseProvider, OneText>(), DispatchProxy.Create<IMySqlExecutor, NoRows>(), new OpenRelays());
        var notes = new List<string>();
        var draft = (await writer.Combat(7, new CombatSpell[0], new[] { Line(CombatCast.Aggro, 40, "Die!", 0, "What?"), Line(CombatCast.LowHealth, 100, null, 15), Line(CombatCast.Death, 100, "Argh") }, notes)).Single();

        Assert.That(Events(draft), Is.EqualTo("4 0 [] 1(5); 2 0 [15 0 0 0] 25(), 1(1150)"));
        Assert.That((int)Json(draft).SelectToken("script.events[0].chance")!, Is.EqualTo(40));
        Assert.That(notes, Has.Count.EqualTo(2), "the texts which broadcast_text does not have");
    }

    [Test]
    public async Task SpeaksWithASpell()
    {
        var writer = new MangosScriptDraftWriter(DispatchProxy.Create<IDatabaseProvider, OneText>(), DispatchProxy.Create<IMySqlExecutor, NoRows>(), new OpenRelays());
        var spell = new CombatSpell
        {
            Spell = 1, Cast = CombatCast.Timed, FirstMin = 1000, FirstMax = 2000, RepeatMin = 3000, RepeatMax = 4000, Lines = [new SceneStep { Kind = SceneStepKind.Talk, Entry = 7, Time = 0, Text = "Die!" }]
        };
        var draft = (await writer.Combat(7, [spell], [], new List<string>())).Single();
        Assert.That(Events(draft), Is.EqualTo("0 1025 [1000 2000 3000 4000] 11(1 1 0), 1(5)"));
    }

    [TestCase(true, "25 OriginalTarget; 37 OriginalTarget")]
    [TestCase(false, "25 OriginalTarget; 3 OriginalTarget", Description = "nothing gives the script a player")]
    public async Task WhoComesToThePlayerNeedsNoPlace(bool hasPlayer, string expected)
    {
        var trigger = hasPlayer ? new SceneTrigger { Kind = SceneTriggerKind.QuestAccept, Id = 4, Entry = 7, TimeMs = 0, Description = "" } : null;
        var notes = new List<string>();
        var drafts = await Writer(new OpenRelays()).Scene(7, [new SceneStep { Kind = SceneStepKind.Move, Entry = 7, Time = 0, Position = [50, 60, 7], ToPlayer = true }], null, trigger, notes);
        Assert.That(string.Join("; ", drafts.SelectMany(d => Json(d)["rows"] ?? Enumerable.Empty<Newtonsoft.Json.Linq.JToken>()).Select(r => $"{r["command"]} {r["target"]}")), Is.EqualTo(expected));
        Assert.That(notes.Exists(n => n.Contains("where the player stands")), Is.EqualTo(!hasPlayer));
    }

    /// <summary>The core starts the next relay when it is there. A row has one buddy: who is not the source goes to the place of this play.</summary>
    [TestCase(7u, "21 OriginalTarget; 25 OriginalTarget; 37 Buddy; 1 OriginalTarget; 21 OriginalTarget")]
    [TestCase(8u, "21 OriginalTarget; 25 OriginalTarget; 3 OriginalTarget; Wait 5000; 1 OriginalTarget; 21 OriginalTarget")]
    public async Task WhoGoesToAThingWaitsUntilItIsThere(uint actor, string expected)
    {
        var pile = new SceneGoal(new SpellTargetEntry(SpellTargetKind.GameObject, 175784), 1, false);
        SceneStep[] steps =
        [
            new() { Kind = SceneStepKind.Move, Entry = actor, Time = 0, MovesMs = 5000, Position = [50, 60, 7], Goal = pile },
            new() { Kind = SceneStepKind.Emote, Entry = actor, Time = 5000, Id = 16 }
        ];
        var drafts = await Writer(new OpenRelays()).Scene(7, steps, null, null, []);
        var rows = drafts.Reverse().SelectMany(d => Json(d)["rows"] ?? Enumerable.Empty<Newtonsoft.Json.Linq.JToken>()).ToList();
        Assert.That(rows.Select(r => r["command"] is { } command ? $"{command} {r["target"]}" : $"{r["kind"]} {r["milliseconds"]}"), Is.EquivalentTo(expected.Split("; ")));
        if (actor == 7)
            Assert.That(rows.Single(r => (string?)r["target"] == "Buddy")["buddy"]!["isGameObject"], Is.EqualTo(new Newtonsoft.Json.Linq.JValue(true)));
    }

    [Test]
    public async Task SceneTurnsAndChangesStates()
    {
        SceneStep Step(SceneStepKind kind, uint entry = 7, uint id = 0, uint? target = null, bool onPlayer = false, float? facing = null) =>
            new() { Kind = kind, Entry = entry, Time = 0, Id = id, TargetEntry = target, TargetsPlayer = onPlayer, TargetsSelf = target == null && !onPlayer, Orientation = facing };
        var steps = new[]
        {
            Step(SceneStepKind.Turn, facing: 1.5f), Step(SceneStepKind.Turn, target: 8), Step(SceneStepKind.Turn, 8, target: 7), Step(SceneStepKind.Turn, 8, target: 9, facing: 2),
            Step(SceneStepKind.Turn, onPlayer: true, facing: 3), Step(SceneStepKind.StandState, id: 8), Step(SceneStepKind.EmoteState, 8, 69), Step(SceneStepKind.RemoveNpcFlags, id: 3),
            Step(SceneStepKind.Faction, id: 14), Step(SceneStepKind.UpdateTemplate, id: 42034), Step(SceneStepKind.KillCredit, 8, 77, onPlayer: true),
            Step(SceneStepKind.Attack, onPlayer: true)
        };
        var draft = (await Writer(new OpenRelays()).Scene(7, steps, null, null, new List<string>())).Single();
        var rows = Json(draft)["rows"]!.Select(r =>
            $"{r["command"]} {r["source"]}>{r["target"]} {r.SelectToken("buddy.entry") ?? "-"} {string.Join(",", r["params"]!.Select(p => $"{p["name"]}={p["value"]}"))}".Trim());
        Assert.That(rows, Is.EqualTo(new[]
        {
            "3 OriginalSource>OriginalTarget - O=1.5", "36 OriginalSource>Buddy 8", "36 Buddy>OriginalSource 8", "3 Buddy>OriginalTarget 8 O=2",
            "3 OriginalSource>OriginalTarget - O=3", "28 OriginalSource>OriginalTarget - Stand state=8", "1 Buddy>OriginalTarget 8 Emote=69",
            "29 OriginalSource>OriginalTarget - NPC flags=3,Mode=0", "22 OriginalSource>OriginalTarget - Faction=14", "44 OriginalSource>OriginalTarget - New creature=42034",
            "8 Buddy>OriginalTarget 8 Creature=77", "26 OriginalSource>OriginalTarget -"
        }));
    }

    [Test]
    public async Task JumpTakesAsLongAsInTheSniff()
    {
        Assert.That(JumpSpeed.Of(18.165f, 1.038f, 19.2911f), Is.EqualTo(new JumpSpeed(17.5f, 10, 19.2911f * 1.038f * 1.038f / 8)));
        Assert.That(JumpSpeed.Of(5, 0, 19), Is.Null);
        var step = new SceneStep { Kind = SceneStepKind.Jump, Entry = 7, Time = 0, Position = new float[] { 1, 2, 3 }, Jump = new JumpSpeed(17.5f, 10, 2.6f) };
        var row = Json((await Writer(new OpenRelays()).Scene(7, new[] { step }, null, null, new List<string>())).Single())["rows"]!.Single();
        Assert.That($"{row["command"]} {row["variant"]} {string.Join(",", row["params"]!.Select(p => $"{p["name"]}={p["value"]}"))}",
            Is.EqualTo("20 Movement: Jump X=1,Y=2,Z=3,Speed=17.5,Vertical speed=10"));
    }

    [Test]
    public async Task WhoIsTeleportedDoesNotWalk()
    {
        var step = new SceneStep { Kind = SceneStepKind.Teleport, Entry = 7, Time = 0, Id = 571, Position = [1, 2, 3], Orientation = 1.5f };
        var row = Json((await Writer(new OpenRelays()).Scene(7, [step], null, null, new List<string>())).Single())["rows"]!.Single();
        Assert.That($"{row["command"]} {row["variant"]} {string.Join(",", row["params"]!.Select(p => $"{p["name"]}={p["value"]}"))}", Is.EqualTo("3 Teleport to position X=1,Y=2,Z=3,O=1.5"));
    }

    [Test]
    public async Task SceneDoesNotTakeTheRelayOfAnotherUnsavedOne()
    {
        Assert.That(await RelayOfNewScene(), Is.EqualTo(700));
        Assert.That(await RelayOfNewScene((700, """[{"kind": "Comment"}]"""), (701, """[{"kind": "Comment"}]""")), Is.EqualTo(702));
        Assert.That(await RelayOfNewScene((700, "[]")), Is.EqualTo(700), "a new script without steps is free");
    }

    /// <summary>The script of what the player did summons the creature and starts the relay with the player.</summary>
    [TestCase(SceneTriggerKind.UseGameObject, true, 0u, "GoTemplateUse 9", "OriginalSource")]
    [TestCase(SceneTriggerKind.UseItem, false, 33u, "Event 33", "OriginalSource")]
    [TestCase(SceneTriggerKind.GossipSelect, false, 0u, "Gossip 4", "OriginalTarget")]
    public async Task WhatThePlayerDidSummonsTheActor(SceneTriggerKind kind, bool isGameObject, uint sent, string script, string player)
    {
        var cause = new SceneTrigger { Kind = kind, Id = 4, Entry = 9, IsGameObject = isGameObject, TimeMs = 0, Description = "" };
        var summon = new SceneStep { Kind = SceneStepKind.Summon, Entry = 9, Id = 7, Time = 1000, Position = [1, 2, 3], FromMain = 80 };
        var trigger = new SceneTrigger { Kind = SceneTriggerKind.Spawn, Id = 0, Entry = 7, TimeMs = 1000, Description = "", Summon = new SceneSummon(cause, sent == 0 ? null : sent, summon) };
        var notes = new List<string>();
        var drafts = await Writer(new OpenRelays()).Scene(7, [new SceneStep { Kind = SceneStepKind.KillCredit, Entry = 7, Time = 0, Id = 5 }], null, trigger, notes);
        var starter = Json(drafts[1]);
        Assert.That($"{starter["type"]} {starter["id"]}", Is.EqualTo(script));
        Assert.That(string.Join("; ", starter["rows"]!.Select(r => r["milliseconds"] is { } wait ? $"{wait}" : $"{r["command"]} {r["source"]} {r["target"]} {r["buddy"]?["searchRadius"] ?? r["buddy"]?["radius"]}".TrimEnd())),
            Does.StartWith("1000; 10 OriginalSource OriginalTarget; 45 Buddy " + player));
        // the source of the relay is the creature, and the player is its target
        Assert.That(Json(drafts[0]).SelectToken("rows[0].source")!.ToString(), Is.EqualTo("OriginalSource"));
        Assert.That(notes, Has.None.Contains("needs the player"));
    }

    /// <summary>The script of the option lets the player cast the spell which summons the creature, and that one starts the relay itself.</summary>
    [Test]
    public async Task TheOptionLetsThePlayerSummonTheActor()
    {
        var cause = new SceneTrigger { Kind = SceneTriggerKind.GossipSelect, Id = 4, Entry = 9, TimeMs = 0, Description = "" };
        var cast = new SceneStep { Kind = SceneStepKind.PlayerCast, Entry = 9, Id = 82852, Time = 0, TargetsPlayer = true };
        var trigger = new SceneTrigger { Kind = SceneTriggerKind.Spawn, Id = 0, Entry = 7, TimeMs = 0, Description = "", SummonedByPlayer = true, Summon = new SceneSummon(cause, null, cast) };
        var drafts = await Writer(new OpenRelays()).Scene(7, [new SceneStep { Kind = SceneStepKind.KillCredit, Entry = 7, Time = 0, Id = 5 }], null, trigger, []);
        var ofOption = drafts.Select(Json).Single(d => $"{d["type"]} {d["id"]}" == "Gossip 4");
        Assert.That(string.Join("; ", ofOption["rows"]!.Select(r => $"{r["command"]} {r["source"]} {r["target"]}")), Is.EqualTo("15 OriginalTarget OriginalTarget"));
        Assert.That(drafts, Has.Count.GreaterThan(2), "and the creature starts its relay");
    }

    [TestCase(true, "action_script_id action_menu_id")]
    [TestCase(false, "action_script_id")]
    public async Task TheOptionClosesTheWindow(bool closes, string expected)
    {
        var trigger = new SceneTrigger { Kind = SceneTriggerKind.GossipSelect, Id = 4, Option = 1, Entry = 7, TimeMs = 0, Description = "", ClosesGossip = closes };
        var drafts = await Writer(new OpenRelays()).Scene(7, [new SceneStep { Kind = SceneStepKind.Emote, Entry = 7, Time = 0, Id = 5 }], null, trigger, []);
        var option = drafts.Select(Json).Single(d => (string?)d["table"] == "gossip_menu_option");
        Assert.That(string.Join(" ", ((Newtonsoft.Json.Linq.JObject)option["fields"]!).Properties().Select(p => p.Name)), Is.EqualTo(expected));
        if (closes)
            Assert.That((int)option["fields"]!["action_menu_id"]!, Is.EqualTo(-1));
    }
}
