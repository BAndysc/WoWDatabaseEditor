using WowPacketParser.Proto;
using WDE.PacketViewer.Mcp.SniffEvents;
using WDE.Common.Services;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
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

public class DbScriptSceneReaderTests
{
    private const uint Entry = 7;

    private sealed class Scripts : IMcpToolCaller
    {
        public Dictionary<DbScriptReference, string> Rows { get; } = new();
        public string? Events { get; init; }
        /// <summary>Of single creatures, the others have <see cref="Events"/>.</summary>
        public Dictionary<long, string> EventsOf { get; } = new();
        public bool Has(string tool) => tool == ScriptTools.DbScriptGet || tool == ScriptTools.EventAiGet && (Events != null || EventsOf.Count > 0);
        public Task<string> Call(string tool, object arguments, CancellationToken token = default) =>
            tool == ScriptTools.EventAiGet ? Task.FromResult($$"""{"script": {"events": [{{EventsOf.GetValueOrDefault(((EventAiReference)arguments).EntryOrGuid, Events ?? "")}}]}, "fromOpenDocument": false}""") : Rows.TryGetValue((DbScriptReference)arguments, out var rows) ? Task.FromResult($$"""{"rows": [{{rows}}]}""") : throw new McpNotFoundException("no script");
    }

    internal static IDatabaseSelectResult Table(params object[][] rows)
    {
        var result = Substitute.For<IDatabaseSelectResult>();
        result.Rows.Returns(rows.Length);
        result.GetEnumerator().Returns(_ => Enumerable.Range(0, rows.Length).GetEnumerator());
        result.Value(Arg.Any<int>(), Arg.Any<int>()).Returns(call => rows[call.ArgAt<int>(0)][call.ArgAt<int>(1)]);
        return result;
    }

    [Test]
    public async Task AScriptGoesAlongThePathItStarts()
    {
        var tools = new Scripts
        {
            Rows =
            {
                [new DbScriptReference(DbScriptTable.Event, 1)] = """
                    {"kind": "Wait", "milliseconds": 1000}, {"kind": "Step", "command": 20, "variant": "Movement: Waypoint", "source": "OriginalSource", "params": [{"name": "Path id", "value": 3}]}
                    """,
                [new DbScriptReference(DbScriptTable.CreatureMovement, 70)] = """
                    {"kind": "Wait", "milliseconds": 500}, {"kind": "Step", "command": 1, "source": "OriginalSource", "params": [{"name": "Emote", "value": 5}]}
                    """
            }
        };
        var points = Table([0f, 0f, 0f, 2000, 0], [25f, 0f, 0f, 0, 70]);
        var executor = Substitute.For<IMySqlExecutor>();
        executor.ExecuteSelectSql(Arg.Is<string>(q => q.Contains("creature_movement_template") && q.Contains("`Entry` = 7") && q.Contains("`PathId` = 3")))
            .Returns(points);

        var reader = new DbScriptSceneReader(Substitute.For<IDatabaseProvider>(), executor, tools, []);
        var scene = (await reader.Read(new SceneScripts(new DbScriptReference(DbScriptTable.Event, 1), null, ScriptDrafts.None), new SceneContent(Entry, [Entry], []))).Single();

        Assert.That(scene.Steps.Select(s => s.Kind), Is.EqualTo(new[] { SceneStepKind.Move, SceneStepKind.Emote }));
        // it waits at the first point, and walks 25 yards in 10 s
        Assert.That(scene.Steps[0].Time, Is.EqualTo(new TimeRange(3000, 3000)));
        Assert.That(scene.Steps[1].Time, Is.EqualTo(new TimeRange(12000, 15000)));
    }

    [TestCase("""{"kind": "Step", "command": 9, "source": "Buddy", "buddy": {"mode": "NearestByEntry", "entry": 190643, "searchValue": 50, "isGameObject": true}}""")]
    [TestCase("""{"kind": "Step", "command": 9, "source": "OriginalSource", "params": [{"name": "Gameobject", "value": 100}]}""")]
    public async Task AnObjectIsRespawnedByItsEntryOrGuid(string row)
    {
        var script = new DbScriptReference(DbScriptTable.Event, 1);
        var spawn = Substitute.For<IGameObject>();
        spawn.Entry.Returns(190643u);
        var database = Substitute.For<IDatabaseProvider>();
        database.GetGameObjectByGuidAsync(Arg.Any<uint>(), 100).Returns(spawn);
        var reader = new DbScriptSceneReader(database, Substitute.For<IMySqlExecutor>(), new Scripts { Rows = { [script] = row } }, []);
        var step = (await reader.Read(new SceneScripts(script, null, ScriptDrafts.None), new SceneContent(Entry, [Entry], []))).Single().Steps.Single();
        Assert.That((step.Kind, step.Entry, step.Ids.Single()), Is.EqualTo((SceneStepKind.SummonObject, Entry, 190643u)));
    }

    [Test]
    public async Task AnEventWithoutARelayIsASceneToo()
    {
        var tools = new Scripts
        {
            Events = """{"id": 8, "params": [48845, -1, 0, 0], "actions": [{"id": 5, "params": [113, 0, 0]}, {"id": 22, "params": [2, 0, 0]}]}, {"id": 8, "params": [5, -1, 0, 0], "actions": [{"id": 22, "params": [2, 0, 0]}]}"""
        };
        var reader = new DbScriptSceneReader(Substitute.For<IDatabaseProvider>(), Substitute.For<IMySqlExecutor>(), tools, []);
        var scene = (await reader.Read(new SceneScripts(null, null, ScriptDrafts.None), new SceneContent(Entry, [Entry], []))).Single();
        Assert.That(scene.Trigger, Has.Property(nameof(ScriptedTrigger.Id)).EqualTo(48845u));
        Assert.That(scene.Steps.Single(), Has.Property(nameof(ScriptedStep.Kind)).EqualTo(SceneStepKind.Emote));
        Assert.That(scene.Notes.Single(), Does.Contain("changes the phase"));
    }

    [TestCase("OriginalTarget", LostReason.None)]
    [TestCase("OriginalSource", LostReason.NoPlayer)]
    public async Task ACreditNeedsAPlayer(string target, LostReason lost)
    {
        var script = new DbScriptReference(DbScriptTable.Event, 1);
        var scene = await ReadOne(new Scripts
        {
            Rows = { [script] = $$"""{"kind": "Step", "command": 8, "source": "OriginalSource", "target": "{{target}}", "params": [{"name": "Creature", "value": 5}]}""" }
        }, script);
        Assert.That(scene.Steps.Single().Lost, Is.EqualTo(lost));
    }

    /// <summary>Who starts the relay is its source, and the creature with the event its target.</summary>
    [TestCase(EventAiTarget.Self, "OriginalSource", Entry)]
    [TestCase(EventAiTarget.Spawner, "OriginalSource", 8u)]
    [TestCase(EventAiTarget.Spawner, "OriginalTarget", Entry)]
    public async Task TheRelayOfAnEventHasTheTargetOfTheActionAsItsSource(EventAiTarget target, string source, uint actor)
    {
        var tools = new Scripts
        {
            Events = $$"""{"id": 11, "actions": [{"id": 53, "params": [{"index": 0, "value": 700}, {"index": 1, "value": {{(int)target}}}]}]}""",
            Rows = { [new DbScriptReference(DbScriptTable.Relay, 700)] = Emote.Replace("OriginalSource", source) }
        };
        var scenes = await new DbScriptSceneReader(Substitute.For<IDatabaseProvider>(), Substitute.For<IMySqlExecutor>(), tools, [])
            .Read(new SceneScripts(null, null, ScriptDrafts.None), new SceneContent(Entry, [Entry], []) { SummonerEntry = 8 });
        Assert.That(scenes.Single().Steps.Single().Entry, Is.EqualTo(actor));
    }

    [Test]
    public async Task ThePlayerIsTheSourceOfAUsedObject()
    {
        var script = new DbScriptReference(DbScriptTable.GoTemplateUse, 1);
        static string Credit(string source, string target) => $$"""{"kind": "Step", "command": 8, "source": "{{source}}", "target": "{{target}}", "buddy": {"mode": "NearestByEntry", "entry": 9, "searchValue": 5}, "params": [{"name": "Creature", "value": 5}]}""";
        var scene = await ReadOne(new Scripts { Rows = { [script] = $"{Credit("OriginalSource", "OriginalTarget")}, {Credit("Buddy", "OriginalTarget")}, {Credit("Buddy", "OriginalSource")}" } }, script);
        Assert.That(scene.Steps.Select(s => s.Lost), Is.EqualTo(new[] { LostReason.None, LostReason.NoPlayer, LostReason.None }));
    }

    [TestCase(Entry, Entry)]
    [TestCase(8u, 8u)]
    public async Task TheOneWithTheQuestIsTheSource(uint giver, uint source)
    {
        var script = new DbScriptReference(DbScriptTable.QuestEnd, 3);
        var relation = Substitute.For<IQuestRelation>();
        relation.Entry.Returns(giver);
        relation.Type.Returns(QuestRelationObjectType.Creature);
        var database = Substitute.For<IDatabaseProvider>();
        database.GetQuestEnders(3).Returns([relation]);
        var executor = Substitute.For<IMySqlExecutor>();
        var users = Table([3u]);
        executor.ExecuteSelectSql(Arg.Is<string>(q => q.Contains("CompleteScript"))).Returns(users);

        var scene = (await new DbScriptSceneReader(database, executor, new Scripts { Rows = { [script] = Emote } }, []).Read(new SceneScripts(script, null, ScriptDrafts.None), new SceneContent(Entry, [Entry], []))).Single();

        Assert.That(scene.Steps.Single().Entry, Is.EqualTo(source));
    }

    [Test]
    public void AnEventForDebugBuildsNeverRuns() =>
        Assert.That(EventAiScriptReader.DeadEventsOf([new EventAiEvent { Id = EventAiEventType.Aggro, Flags = EventAiEventFlags.DebugOnly }]).Single().Reason, Is.EqualTo(DeadEventReason.DebugOnly));

    [Test]
    public void SwappedHealthNeverRuns() =>
        Assert.That(EventAiScriptReader.DeadEventsOf([new EventAiEvent { Id = EventAiEventType.Health, Params = [30, 0] }, new EventAiEvent { Id = EventAiEventType.Health, Params = [0, 30] }]).Select(e => (e.Index, e.Reason)),
            Is.EqualTo(new[] { (1, DeadEventReason.EmptyRange) }));

    [TestCase(EventAiEventType.TimerInCombat, CombatTarget.Nobody)]
    [TestCase(EventAiEventType.Aggro, CombatTarget.Victim)]
    public void NobodyInvokesATimer(EventAiEventType type, CombatTarget target) =>
        Assert.That(ScriptedSpells.Read(new EventAiEvent { Id = type }, new EventAiAction(EventAiActionType.Cast, [5, (long)EventAiTarget.Invoker]))!.Target, Is.EqualTo(target));

    [Test]
    public async Task ABuddyByGuidNeedsASpawn()
    {
        var script = new DbScriptReference(DbScriptTable.Event, 1);
        var database = Substitute.For<IDatabaseProvider>();
        database.GetCreatureByGuidAsync(8, 99).Returns((ICreature?)null);
        var tools = new Scripts { Rows = { [script] = """{"kind": "Step", "command": 1, "source": "Buddy", "buddy": {"mode": "ByGuid", "entry": 8, "searchValue": 99}, "params": [{"name": "Emote", "value": 5}]}""" } };

        var scene = (await new DbScriptSceneReader(database, Substitute.For<IMySqlExecutor>(), tools, []).Read(new SceneScripts(script, null, ScriptDrafts.None), new SceneContent(Entry, [Entry], []))).Single();

        Assert.That(scene.Steps.Single().Lost, Is.EqualTo(LostReason.NoSuchSpawn));
    }

    private const string Emote = """{"kind": "Step", "command": 1, "source": "OriginalSource", "params": [{"name": "Emote", "value": 5}]}""";

    private static async Task<ScriptedScene> ReadOne(Scripts tools, DbScriptReference script, IMySqlExecutor? executor = null) =>
        (await new DbScriptSceneReader(Substitute.For<IDatabaseProvider>(), executor ?? Substitute.For<IMySqlExecutor>(), tools, []).Read(new SceneScripts(script, null, ScriptDrafts.None), new SceneContent(Entry, [Entry], []))).Single();

    [TestCase(8, 50, 1, Description = "the server runs both events of a spell hit")]
    [TestCase(8, 51, 0, Description = "another spell")]
    [TestCase(2, 50, 1, Description = "both events of its health")]
    [TestCase(2, 20, 0, Description = "later in the fight")]
    public async Task AllEventsOfTheSameMomentComeWithTheRelay(int kind, int param, int credits)
    {
        var relay = new DbScriptReference(DbScriptTable.Relay, 1);
        var scene = await ReadOne(new Scripts
        {
            Rows = { [relay] = Emote },
            Events = $$"""{"id": {{kind}}, "chance": 100, "params": [{"index": 0, "value": 50}, {"index": 1, "value": 0}], "actions": [{"id": 53, "params": [{"index": 0, "value": 1}]}]},""" +
                     $$"""{"id": {{kind}}, "chance": 100, "params": [{"index": 0, "value": {{param}}}, {"index": 1, "value": 0}], "actions": [{"id": 33, "params": [{"index": 0, "value": 9}]}]}"""
        }, relay);
        Assert.That(scene.Steps.Count(s => s.Kind == SceneStepKind.KillCredit && s.Ids.Single() == 9), Is.EqualTo(credits));
    }

    [TestCase(0, null, true)]
    [TestCase(0, 5, true)]
    [TestCase(1, null, false)]
    public async Task ARelayOfADeadEventNeverStarts(int phaseMask, int? chance, bool starts)
    {
        var relay = new DbScriptReference(DbScriptTable.Relay, 1);
        var scene = await ReadOne(new Scripts
        {
            Rows = { [relay] = Emote },
            Events = $$"""{"id": 11, "phaseMask": {{phaseMask}}, "chance": {{chance ?? 100}}, "actions": [{"id": 53, "params": [{"index": 0, "value": 1}]}]}"""
        }, relay);
        Assert.That(scene.NeverStarts == null, Is.EqualTo(starts));
        Assert.That(scene.Trigger?.Kind, Is.EqualTo(starts ? SceneTriggerKind.Spawn : (SceneTriggerKind?)null));
        Assert.That(scene.Notes.Any(n => n.Contains("only in 5%")), Is.EqualTo(chance != null));
    }

    [TestCase(true)]
    [TestCase(false)]
    public async Task AQuestHasToKnowItsScript(bool knows)
    {
        var script = new DbScriptReference(DbScriptTable.QuestStart, 100);
        var executor = Substitute.For<IMySqlExecutor>();
        var quests = knows ? Table([200]) : Table();
        executor.ExecuteSelectSql(Arg.Is<string>(q => q.Contains("quest_template") && q.Contains("`StartScript` = 100"))).Returns(quests);
        var scene = await ReadOne(new Scripts { Rows = { [script] = Emote } }, script, executor);
        Assert.That(scene.NeverStarts == null, Is.EqualTo(knows));
        if (knows)
            Assert.That(scene.Trigger, Is.EqualTo(new ScriptedTrigger(SceneTriggerKind.QuestAccept, 200)));
    }

    [TestCase("", LostReason.Terminated, false)]
    [TestCase("""{"name": "Search creature", "value": 9}""", LostReason.None, true)]
    [TestCase("""{"name": "Search condition", "value": 1}""", LostReason.None, false)]
    public async Task NothingComesAfterTheEnd(string search, LostReason lost, bool isOptional)
    {
        var script = new DbScriptReference(DbScriptTable.Event, 1);
        var scene = await ReadOne(new Scripts { Rows = { [script] = $$"""{{Emote}}, {"kind": "Step", "command": 31, "params": [{{search}}]}, {{Emote}}""" } }, script);
        Assert.That(scene.Steps.Select(s => (s.Lost, s.IsOptional)), Is.EqualTo(new[] { (LostReason.None, false), (lost, isOptional) }));
    }

    [TestCase(true, LostReason.None)]
    [TestCase(false, LostReason.NoCondition)]
    public async Task AStepUnderAMissingConditionIsSkipped(bool exists, LostReason lost)
    {
        var script = new DbScriptReference(DbScriptTable.Event, 1);
        var executor = Substitute.For<IMySqlExecutor>();
        var conditions = exists ? Table([9]) : Table();
        executor.ExecuteSelectSql(Arg.Is<string>(q => q.Contains("`conditions`") && q.EndsWith("= 9"))).Returns(conditions);
        var scene = await ReadOne(new Scripts { Rows = { [script] = """{"kind": "If", "conditionId": 9}, {"kind": "Step", "inIf": true, "command": 1, "source": "OriginalSource", "params": [{"name": "Emote", "value": 5}]}, """ + Emote } }, script, executor);
        Assert.That(scene.Steps.Select(s => s.Lost), Is.EqualTo(new[] { lost, LostReason.None }));
    }

    [Test]
    public void AMissingScriptIsNotAnEmptyOne()
    {
        var tools = new Scripts { Rows = { [new DbScriptReference(DbScriptTable.Event, 1)] = "" } };
        var reader = new DbScriptSceneReader(Substitute.For<IDatabaseProvider>(), Substitute.For<IMySqlExecutor>(), tools, []);
        Task Read(long id) => reader.Read(new SceneScripts(new DbScriptReference(DbScriptTable.Event, id), null, ScriptDrafts.None), new SceneContent(Entry, [Entry], []));
        Assert.That(() => Read(1), Throws.TypeOf<McpToolException>().With.Message.Contains("no steps"));
        Assert.That(() => Read(2), Throws.TypeOf<McpToolException>().With.Message.Contains("does not exist"));
    }

    [Test]
    public async Task TheCastsOfATimedRelayAreRepeated()
    {
        var tools = new Scripts
        {
            Events = """{"id": 1, "flags": 1, "params": [{"index": 0, "value": 5000}, {"index": 1, "value": 6000}, {"index": 2, "value": 7000}, {"index": 3, "value": 8000}], "actions": [{"id": 53, "params": [{"index": 0, "value": 5}]}]}""",
            Rows =
            {
                [new DbScriptReference(DbScriptTable.Relay, 5)] = """
                    {"kind": "Step", "command": 15, "source": "OriginalSource", "target": "OriginalSource", "params": [{"name": "Spell", "value": 50}]}, {"kind": "Wait", "milliseconds": 1000},
                    {"kind": "Step", "command": 15, "source": "OriginalSource", "target": "Buddy", "buddy": {"mode": "NearestByEntry", "entry": 9, "searchValue": 50}, "params": [{"name": "Spell", "value": 51}]}
                    """
            }
        };
        var creature = await new EventAiScriptReader(Substitute.For<IDatabaseProvider>(), Substitute.For<IMySqlExecutor>(), tools).ReadCreature(Entry, Entry, ScriptDrafts.None);
        Assert.That(creature.Ambient.Select(a => (a.Action.Spell, a.Action.TargetEntry, a.Action.RepeatMin, a.Action.RepeatMax)), Is.EqualTo(new[] { (50u, (uint?)null, 7000, 8000), (51u, 9u, 7000, 8000) }));
        Assert.That(creature.Started, Is.Empty);
    }

    [Test]
    public async Task TheEventsOfTheSpawnAreAScene()
    {
        var tools = new Scripts
        {
            Events = """
                {"id": 11, "actions": [{"id": 53, "params": [{"index": 0, "value": 5}, {"index": 1, "value": 0}]}]},
                {"id": 29, "params": [{"index": 0, "value": 6000}, {"index": 1, "value": 6000}], "actions": [{"id": 11, "params": [{"index": 0, "value": 100}, {"index": 1, "value": 11}]}]},
                {"id": 4, "actions": [{"id": 11, "params": [{"index": 0, "value": 200}]}]}
                """,
            Rows = { [new DbScriptReference(DbScriptTable.Relay, 5)] = """{"kind": "Wait", "milliseconds": 1000}, {"kind": "Step", "command": 15, "params": [{"name": "Spell", "value": 50}]}""" }
        };
        var reader = new DbScriptSceneReader(Substitute.For<IDatabaseProvider>(), Substitute.For<IMySqlExecutor>(), tools, []);
        // the relay is a part of it, not another scene
        var scene = (await reader.Read(new SceneScripts(null, null, ScriptDrafts.None), new SceneContent(Entry, [Entry], []))).Single();
        Assert.That(scene.Steps.Select(s => (s.Time.Min, s.Ids.Single(), s.OnSelf)), Is.EqualTo(new[] { (1000, 50u, (bool?)true), (6000, 100u, false) }));
    }

    /// <summary>The spell of the player sends the event, so the player is the source of its script.</summary>
    [TestCase(true, LostReason.None)]
    [TestCase(false, LostReason.NoPlayer)]
    public async Task TheScriptOfAnEventKnowsWhoSendsIt(bool isSent, LostReason lost)
    {
        const uint spell = 5, sent = 33;
        var spells = Substitute.For<IDbcSpellService>();
        spells.Exists(spell).Returns(true);
        spells.GetSpellEffectsCount(spell).Returns(1);
        spells.GetSpellEffectType(spell, 0).Returns(SpellEffectType.SendEvent);
        spells.GetSpellEffectMiscValueA(spell, 0).Returns(sent);
        var events = PlayerEvents.Of([new SniffEvent { Type = SniffEventType.SpellCast, ObjectType = UniversalHighGuid.Player, Spell = spell }], spells);
        var script = new DbScriptReference(DbScriptTable.Event, sent);
        var tools = new Scripts
        {
            Rows = { [script] = """{"kind": "Step", "command": 8, "source": "OriginalSource", "target": "OriginalSource", "params": [{"name": "Creature", "value": 5}]}""" }
        };
        var scene = (await new DbScriptSceneReader(Substitute.For<IDatabaseProvider>(), Substitute.For<IMySqlExecutor>(), tools, [])
            .Read(new SceneScripts(script, null, ScriptDrafts.None), new SceneContent(Entry, [Entry], []) { Events = isSent ? events : PlayerEvents.None })).Single();
        Assert.That(scene.Steps.Single().Lost, Is.EqualTo(lost));
        Assert.That(scene.Trigger, Is.EqualTo(isSent ? new ScriptedTrigger(SceneTriggerKind.SpellEvent, spell) : null));
    }

    /// <summary>The one with the gossip can summon another creature of its own entry.</summary>
    [TestCase(Entry, null)]
    [TestCase(Entry + 1, false)]
    public async Task ASummonedDoubleIsNotTheOneWithTheScript(uint summoned, bool? isByAnother)
    {
        var script = new DbScriptReference(DbScriptTable.QuestEnd, 1);
        var scene = await ReadOne(new Scripts
        {
            Rows =
            {
                [script] = $$"""
                    {"kind": "Step", "command": 10, "source": "OriginalSource", "params": [{"name": "Creature", "value": {{summoned}}}, {"name": "Despawn delay", "value": 5000}, {"name": "X", "value": 1}]},
                    {"kind": "Step", "command": 1, "source": "OriginalSource", "params": [{"name": "Emote", "value": 5}]}
                    """
            }
        }, script);
        Assert.That(scene.Steps.Single(s => s.Kind == SceneStepKind.Emote).IsByAnother, Is.EqualTo(isByAnother));
    }

    /// <summary>It speaks some time after it came.</summary>
    [TestCase(0, 9000, 1)]
    [TestCase(0, 9000, 1, "OriginalTarget", Description = "the player summons it")]
    [TestCase(1, 9000, 0, Description = "it comes again and again")]
    [TestCase(0, 3000, 0, Description = "it is gone before")]
    public async Task ASummonedOneRunsItsTimerOnce(int flags, int stays, int expected, string summoner = "OriginalSource")
    {
        const uint summoned = 8;
        var script = new DbScriptReference(DbScriptTable.QuestEnd, 1);
        var scene = await ReadOne(new Scripts
        {
            EventsOf = { [summoned] = $$"""{"id": 1, "flags": {{flags}}, "params": [{"index": 0, "value": 4000}, {"index": 1, "value": 5000}], "actions": [{"id": 5, "params": [{"index": 0, "value": 25}]}]}""" },
            Rows = { [script] = $$"""{"kind": "Wait", "milliseconds": 1000}, {"kind": "Step", "command": 10, "source": "{{summoner}}", "params": [{"name": "Creature", "value": {{summoned}}}, {"name": "Despawn delay", "value": {{stays}}}, {"name": "X", "value": 1}]}""" }
        }, script);
        Assert.That(scene.Steps.Where(s => s.Kind == SceneStepKind.Emote).Select(s => (s.Entry, s.Time)), Is.EqualTo(Enumerable.Repeat((summoned, new TimeRange(5000, 6000)), expected)));
    }

    /// <summary>One actor signals the other that it is its turn.</summary>
    [TestCase(Entry, 100, 1)]
    [TestCase(0u, 100, 1)]
    [TestCase(9u, 100, 0)]
    [TestCase(Entry, 0, 0)]
    public async Task ASignalStartsTheScriptOfTheOtherActor(uint hears, int radius, int expected)
    {
        const uint other = 8;
        var (first, second) = (new DbScriptReference(DbScriptTable.Relay, 1), new DbScriptReference(DbScriptTable.Relay, 2));
        var tools = new Scripts
        {
            EventsOf = { [other] = $$"""{"id": 30, "params": [{"index": 0, "value": 5}, {"index": 1, "value": {{hears}}}], "actions": [{"id": 53, "params": [{"index": 0, "value": 2}]}]}""" },
            Rows =
            {
                [first] = $$"""
                    {"kind": "Wait", "milliseconds": 1000},
                    {"kind": "Step", "command": 35, "source": "OriginalSource", "target": "OriginalSource", "params": [{"name": "AI event type", "value": 5}, {"name": "Radius", "value": {{radius}}}]}, {{Emote}}
                    """,
                [second] = $$"""{"kind": "Wait", "milliseconds": 500}, {{Emote}}"""
            }
        };
        var reader = new DbScriptSceneReader(Substitute.For<IDatabaseProvider>(), Substitute.For<IMySqlExecutor>(), tools, []);
        var content = new SceneContent(Entry, [Entry, other], []) { Steps = [new SceneStep { Kind = SceneStepKind.Emote, Entry = other, Time = 0 }] };

        var scene = (await reader.Read(new SceneScripts(first, null, ScriptDrafts.None), content)).Single();
        Assert.That(scene.Steps.Where(s => s.Entry == other).Select(s => s.Time.Min), Is.EqualTo(Enumerable.Repeat(1500, expected)));

        // (its own relay is not one of the main actor)
        Assert.That((await reader.Read(new SceneScripts(second, null, ScriptDrafts.None), content)).Single().Steps.Single().Entry, Is.EqualTo(other));
    }

    [Test]
    public async Task ScriptsAtThePointsOfADraftedPathAreOneScene()
    {
        static SniffScriptDraft AtPoint(long id) => MangosDrafts.DbScript(DbScriptTable.CreatureMovement, id,
            [new DbScriptRow { Kind = DbScriptRowKind.Step, Command = DbScriptCommand.Emote, Source = DbScriptObject.OriginalSource, Target = DbScriptObject.OriginalSource, Params = [new DbScriptParameter("Emote", 5)] }]);
        var path = SniffScriptDraft.Insert<MangosPathPoint>(MangosMovementTables.OfEntry, [new() { Entry = Entry, Point = 1, X = 5, WaitTime = 2000, ScriptId = 70 }, new() { Entry = Entry, Point = 2, X = 30, ScriptId = 71 }]);

        var scene = (await new DbScriptSceneReader(Substitute.For<IDatabaseProvider>(), Substitute.For<IMySqlExecutor>(), new Scripts(), [])
            .Read(new SceneScripts(null, null, ScriptDrafts.Of([AtPoint(70), AtPoint(71), path])), new SceneContent(Entry, [Entry], []))).Single();

        Assert.That(scene.Steps.Select(s => s.Kind), Is.EqualTo(new[] { SceneStepKind.Emote, SceneStepKind.Move, SceneStepKind.Emote }));
        // it waits at the first point, and walks 25 yards in 10 s
        Assert.That(scene.Steps[^1].Time, Is.EqualTo(new TimeRange(10500, 13500)));
    }

    [TestCase(false, 1)]
    [TestCase(true, 0)]
    public async Task DraftsCanCountAlone(bool areAlone, int scenes)
    {
        var tools = new Scripts { Rows = { [new DbScriptReference(DbScriptTable.Relay, 1)] = Emote } };
        var draft = MangosDrafts.DbScript(DbScriptTable.Event, 2,
            [new DbScriptRow { Kind = DbScriptRowKind.Step, Command = DbScriptCommand.StartRelay, Source = DbScriptObject.OriginalSource, Target = DbScriptObject.OriginalSource, Params = [new DbScriptParameter(DbScriptParameters.Relay, 1)] }]);
        var read = await new DbScriptSceneReader(Substitute.For<IDatabaseProvider>(), Substitute.For<IMySqlExecutor>(), tools, [])
            .Read(new SceneScripts(null, null, ScriptDrafts.Of([draft], areAlone)), new SceneContent(Entry, [Entry], []));
        Assert.That(read, Has.Count.EqualTo(scenes));
    }
}
