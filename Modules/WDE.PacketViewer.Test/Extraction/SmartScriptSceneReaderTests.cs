using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using NSubstitute;
using NUnit.Framework;
using WDE.Common.Database;
using WDE.Common.Services;
using WDE.Common.Services.Mcp;
using WDE.PacketViewer.Extraction;
using WDE.PacketViewer.Extraction.Drafts;
using WDE.PacketViewer.Extraction.Drafts.Models;
using WDE.PacketViewer.Extraction.Verification;

namespace WDE.PacketViewer.Test.Extraction;

public class SmartScriptSceneReaderTests
{
    private const uint Entry = 7;
    private const int Path = 70, OtherPath = 71;

    private sealed class NoScripts : IMcpToolCaller
    {
        public bool Has(string tool) => false;
        public Task<string> Call(string tool, object arguments, CancellationToken token = default) => throw new McpNotFoundException("no script");
    }

    private static SmartAction Do(SmartActionType id, params long[] parameters) => new(id, ScriptParameters.Create(parameters));
    private static SmartEvent On(SmartEventType id, long[] parameters, params SmartAction[] actions) => new() { Id = id, Params = ScriptParameters.Create(parameters), Actions = actions };

    [Test]
    public async Task AnEscortIsOneScene()
    {
        // it starts the path, and says something at the second point, where it makes a pause
        var script = new SmartScript([
            On(SmartEventType.AcceptedQuest, [1], Do(SmartActionType.WaypointStart, 0, Path)),
            On(SmartEventType.WaypointReached, [2, Path], Do(SmartActionType.WaypointPause, 5000), Do(SmartActionType.Emote, 5))
        ]);
        var dialect = Substitute.For<ISmartScriptDialect>();
        dialect.PathOf(Arg.Any<IDatabaseProvider>(), Path).Returns([new(1, new(0, 0, 0), 0), new(2, new(25, 0, 0), 0), new(3, new(50, 0, 0), 0)]);
        var drafts = ScriptDrafts.Of([new SniffScriptDraft { Tool = ScriptTools.SmartScriptUpdate, Arguments = new SmartScriptDraft(Entry, SmartScriptType.Creature, script) }]);

        var scenes = await new SmartScriptSceneReader(Substitute.For<IDatabaseProvider>(), new NoScripts(), dialect)
            .Read(new SceneScripts(null, null, drafts), new SceneContent(Entry, [Entry], []));

        var steps = scenes.Single().Steps.OrderBy(s => s.Time.Min).Select(s => (s.Kind, s.Time)).ToList();
        Assert.That(steps, Is.EqualTo(new[]
        {
            (SceneStepKind.Move, new TimeRange(0, 0)),
            (SceneStepKind.Emote, new TimeRange(8500, 11500)),
            (SceneStepKind.Move, new TimeRange(13500, 16500))
        }));
    }

    [TestCase(0, 1500, LostReason.SourceIsGone)]
    [TestCase(0, 0, LostReason.None, Description = "the server takes it away a moment later")]
    [TestCase(5000, 1500, LostReason.None, Description = "it despawns after a delay")]
    public async Task NothingRunsAfterItsOwnDespawn(int delay, int wait, LostReason expected)
    {
        var script = new SmartScript([On(SmartEventType.AcceptedQuest, [1], Do(SmartActionType.BeginInlineActionList, 2, 0), Do(SmartActionType.Despawn, delay),
            Do(SmartActionType.After, wait, wait), Do(SmartActionType.Emote, 5))]);
        var drafts = ScriptDrafts.Of([new SniffScriptDraft { Tool = ScriptTools.SmartScriptUpdate, Arguments = new SmartScriptDraft(Entry, SmartScriptType.Creature, script) }]);

        var scenes = await new SmartScriptSceneReader(Substitute.For<IDatabaseProvider>(), new NoScripts(), Substitute.For<ISmartScriptDialect>())
            .Read(new SceneScripts(null, null, drafts), new SceneContent(Entry, [Entry], []));

        Assert.That(scenes.Single().Steps.Single(s => s.Kind == SceneStepKind.Emote).Lost, Is.EqualTo(expected));
    }

    [TestCase(null, true)]
    [TestCase(SmartEventFlags.NotRepeatable, true)]
    [TestCase(SmartEventFlags.NotRepeatable | SmartEventFlags.WhileCharmed, false)]
    public async Task OnlyAFlagLetsTheScriptGoOnUnderControl(SmartEventFlags? flags, bool stops)
    {
        var script = new SmartScript([On(SmartEventType.JustSummoned, [], Do(SmartActionType.Emote, 5)) with { Flags = flags }]);
        var drafts = ScriptDrafts.Of([new SniffScriptDraft { Tool = ScriptTools.SmartScriptUpdate, Arguments = new SmartScriptDraft(Entry, SmartScriptType.Creature, script) }]);

        var scenes = await new SmartScriptSceneReader(Substitute.For<IDatabaseProvider>(), new NoScripts(), Substitute.For<ISmartScriptDialect>())
            .Read(new SceneScripts(null, null, drafts), new SceneContent(Entry, [Entry], []));

        Assert.That(scenes.Single().Steps.Single().StopsUnderControl, Is.EqualTo(stops));
    }

    [TestCase(0, true)]
    [TestCase(1, false)]
    public async Task TheSecondListOfOneMomentIsRefused(int canReplace, bool isRefused)
    {
        SmartEvent Accepts(params long[] quest) => On(SmartEventType.AcceptedQuest, quest, Do(SmartActionType.BeginInlineActionList, 2, canReplace), Do(SmartActionType.Emote, 5));
        // (the editor writes the empty slots, a draft does not)
        var script = new SmartScript([Accepts(1), Accepts(2), Accepts(1, 0, 0)]);
        var drafts = ScriptDrafts.Of([new SniffScriptDraft { Tool = ScriptTools.SmartScriptUpdate, Arguments = new SmartScriptDraft(Entry, SmartScriptType.Creature, script) }]);

        var scenes = await new SmartScriptSceneReader(Substitute.For<IDatabaseProvider>(), new NoScripts(), Substitute.For<ISmartScriptDialect>())
            .Read(new SceneScripts(null, null, drafts), new SceneContent(Entry, [Entry], []));

        Assert.That(scenes.Select(s => s.NeverStarts != null), Is.EqualTo(new[] { false, false, isRefused }));
    }

    [TestCase(1, 5, true)]
    [TestCase(2, 5, false)]
    [TestCase(1, 6, false)]
    public async Task TheSameEventMustNotBeThereTwice(int quest, int emote, bool isTwice)
    {
        var script = new SmartScript([On(SmartEventType.AcceptedQuest, [1], Do(SmartActionType.Emote, 5)), On(SmartEventType.AcceptedQuest, [quest], Do(SmartActionType.Emote, emote))]);
        var drafts = ScriptDrafts.Of([new SniffScriptDraft { Tool = ScriptTools.SmartScriptUpdate, Arguments = new SmartScriptDraft(Entry, SmartScriptType.Creature, script) }]);

        var scenes = await new SmartScriptSceneReader(Substitute.For<IDatabaseProvider>(), new NoScripts(), Substitute.For<ISmartScriptDialect>())
            .Read(new SceneScripts(null, null, drafts), new SceneContent(Entry, [Entry], []));

        Assert.That(scenes.Select(s => s.NeverStarts != null), Is.EqualTo(new[] { false, isTwice }));
        // (another event of the same moment is only told)
        Assert.That(scenes[0].Notes, quest == 1 ? Has.One.Contains(isTwice ? "remove it" : "both happen") : Is.Empty);
    }

    [TestCase(SmartEventType.AcceptedQuest, true)]
    [TestCase(SmartEventType.Respawn, false)]
    public async Task AnEventOfAPlayerHasToBeRepeatable(SmartEventType type, bool isTold)
    {
        var script = new SmartScript([On(type, [1], Do(SmartActionType.Emote, 5)) with { Flags = SmartEventFlags.NotRepeatable }]);
        var drafts = ScriptDrafts.Of([new SniffScriptDraft { Tool = ScriptTools.SmartScriptUpdate, Arguments = new SmartScriptDraft(Entry, SmartScriptType.Creature, script) }]);

        var scenes = await new SmartScriptSceneReader(Substitute.For<IDatabaseProvider>(), new NoScripts(), Substitute.For<ISmartScriptDialect>())
            .Read(new SceneScripts(null, null, drafts), new SceneContent(Entry, [Entry], []));

        Assert.That(scenes.Single().Notes.Any(n => n.Contains("not repeatable")), Is.EqualTo(isTold));
    }

    [TestCase(SmartActionType.Cast, SmartTargetType.Self, true)]
    [TestCase(SmartActionType.InvokerCast, SmartTargetType.Self, false, Description = "the player casts it")]
    [TestCase(SmartActionType.InvokerCast, SmartTargetType.Invoker, false)]
    [TestCase(SmartActionType.Cast, SmartTargetType.Invoker, false)]
    public async Task ACastWhichSummonsStartsTheScriptOfTheSummon(SmartActionType cast, SmartTargetType caster, bool isOwnStep)
    {
        const uint spell = 50, summon = Entry + 1;
        var spells = Substitute.For<IDbcSpellService>();
        spells.Exists(spell).Returns(true);
        spells.GetSpellEffectsCount(spell).Returns(1);
        spells.GetSpellEffectType(spell, 0).Returns(SpellEffectType.Summon);
        spells.GetSpellEffectMiscValueA(spell, 0).Returns(summon);
        SniffScriptDraft Draft(uint entry, SmartEvent e) => new() { Tool = ScriptTools.SmartScriptUpdate, Arguments = new SmartScriptDraft(entry, SmartScriptType.Creature, new SmartScript([e])) };
        var drafts = ScriptDrafts.Of([Draft(Entry, On(SmartEventType.AcceptedQuest, [1], Do(cast, spell) with { Source = new SmartTarget(caster) })), Draft(summon, On(SmartEventType.Respawn, [], Do(SmartActionType.Emote, 5)))]);

        var scenes = await new SmartScriptSceneReader(Substitute.For<IDatabaseProvider>(), new NoScripts(), Substitute.For<ISmartScriptDialect>())
            .Read(new SceneScripts(null, null, drafts), new SceneContent(Entry, [Entry, summon], []) { Spells = spells });

        Assert.That(scenes.Single().Steps.Select(s => (s.Entry, s.Kind)),
            Is.EqualTo(new[] { (Entry, SceneStepKind.Cast), (summon, SceneStepKind.Emote) }.Skip(isOwnStep ? 0 : 1)));
    }

    [Test]
    public async Task AMissingTimedListIsTold()
    {
        const uint list = Entry * 100;
        var script = new SmartScript([On(SmartEventType.AcceptedQuest, [1], Do(SmartActionType.CallTimedActionList, list))]);
        var drafts = ScriptDrafts.Of([new SniffScriptDraft { Tool = ScriptTools.SmartScriptUpdate, Arguments = new SmartScriptDraft(Entry, SmartScriptType.Creature, script) }]);

        var scenes = await new SmartScriptSceneReader(Substitute.For<IDatabaseProvider>(), new NoScripts(), Substitute.For<ISmartScriptDialect>())
            .Read(new SceneScripts(null, null, drafts), new SceneContent(Entry, [Entry], []));

        Assert.That(scenes.Single().Notes, Has.Some.Contains(list.ToString()));
    }

    [Test]
    public async Task AWalkDoesNotKnowWhatComesAfterIt()
    {
        var script = new SmartScript([On(SmartEventType.AcceptedQuest, [1],
            Do(SmartActionType.WaypointStart, 1, Path), Do(SmartActionType.After, 60000, 60000), Do(SmartActionType.SetRun, 0),
            Do(SmartActionType.MoveToPosition, 1) with { Target = SmartTarget.At(500, 0, 0, 0) })]);
        var dialect = Substitute.For<ISmartScriptDialect>();
        dialect.PathOf(Arg.Any<IDatabaseProvider>(), Path).Returns([new(1, new(0, 0, 0), 0), new(2, new(70, 0, 0), 0)]);
        dialect.RunsOnPath(Arg.Any<ScriptParameters>()).Returns(true);
        var drafts = ScriptDrafts.Of([new SniffScriptDraft { Tool = ScriptTools.SmartScriptUpdate, Arguments = new SmartScriptDraft(Entry, SmartScriptType.Creature, script) }]);

        var scenes = await new SmartScriptSceneReader(Substitute.For<IDatabaseProvider>(), new NoScripts(), dialect)
            .Read(new SceneScripts(null, null, drafts), new SceneContent(Entry, [Entry], []));

        var walk = scenes.Single().Steps.Single(s => s.Route != null);
        Assert.That((walk.Runs, walk.Route![0]), Is.EqualTo(((bool?)true, new ScenePosition(0, 0, 0))));
    }

    [Test]
    public async Task APauseWithoutAListCounts()
    {
        var scene = await ReadFirst(Draft(Entry, SmartScriptType.Creature, On(SmartEventType.AcceptedQuest, [1],
            Do(SmartActionType.Wait, 2000), Do(SmartActionType.Emote, 5), Do(SmartActionType.Wait, 3000), Do(SmartActionType.Emote, 6))));

        Assert.That(scene.Steps.Select(s => s.Time), Is.EqualTo(new[] { new TimeRange(2000, 2000), new TimeRange(5000, 5000) }));
    }

    [Test]
    public async Task WhatComesAfterTheMovementWaitsForTheEndOfThePath()
    {
        var dialect = Substitute.For<ISmartScriptDialect>();
        dialect.PathOf(Arg.Any<IDatabaseProvider>(), Path).Returns([new(1, new(0, 0, 0), 0), new(2, new(50, 0, 0), 0)]);
        var drafts = ScriptDrafts.Of([Draft(Entry, SmartScriptType.Creature, On(SmartEventType.AcceptedQuest, [1],
            Do(SmartActionType.WaypointStart, 0, Path), Do(SmartActionType.AfterMovement), Do(SmartActionType.After, 1000), Do(SmartActionType.Emote, 5)))]);

        var scenes = await new SmartScriptSceneReader(Substitute.For<IDatabaseProvider>(), new NoScripts(), dialect)
            .Read(new SceneScripts(null, null, drafts), new SceneContent(Entry, [Entry], []));

        Assert.That(scenes.Single().Steps.Single(s => s.Kind == SceneStepKind.Emote).Time, Is.EqualTo(new TimeRange(18000, 24000)));
    }

    [TestCase(1f, 3256, 3256)]
    [TestCase(30f, 0, 10_000, Description = "nobody saw that way: it takes some time")]
    public async Task TheSniffTellsHowLongAWayTakesWhenItsStartIsNotKnown(float seenAt, int min, int max)
    {
        var drafts = ScriptDrafts.Of([Draft(Entry, SmartScriptType.Creature, On(SmartEventType.AcceptedQuest, [1],
            Do(SmartActionType.MoveToPosition, 1) with { Target = SmartTarget.At(0, 0, 0, 0) }, Do(SmartActionType.AfterMovement), Do(SmartActionType.Emote, 5)))]);
        var seen = new SceneStep { Kind = SceneStepKind.Move, Entry = Entry, Time = 0, Position = [seenAt, 0, 0], MovesMs = 3256 };

        var scenes = await new SmartScriptSceneReader(Substitute.For<IDatabaseProvider>(), new NoScripts(), Substitute.For<ISmartScriptDialect>())
            .Read(new SceneScripts(null, null, drafts), new SceneContent(Entry, [Entry], []) { Steps = [seen] });

        Assert.That(scenes.Single().Steps.Single(s => s.Kind == SceneStepKind.Emote).Time, Is.EqualTo(new TimeRange(min, max)));
    }

    [Test]
    public async Task WhoIsSummonedTogetherWithTheMainOnePlaysItsOwnEvent()
    {
        const uint totem = 9;
        var drafts = ScriptDrafts.Of([Draft(Entry, SmartScriptType.Creature, On(SmartEventType.JustSummoned, [], Do(SmartActionType.Emote, 5))),
            Draft((int)totem, SmartScriptType.Creature, On(SmartEventType.JustSummoned, [], Do(SmartActionType.Wait, 6000), Do(SmartActionType.Despawn)))]);

        var scenes = await new SmartScriptSceneReader(Substitute.For<IDatabaseProvider>(), new NoScripts(), Substitute.For<ISmartScriptDialect>())
            .Read(new SceneScripts(null, null, drafts), new SceneContent(Entry, [Entry, totem], []) { SummonedTogether = [totem] });

        Assert.That(scenes.Single().Steps.Single(s => s.Kind == SceneStepKind.Despawn), Has.Property("Entry").EqualTo(totem).And.Property("Time").EqualTo(new TimeRange(6000, 6000)));
    }

    /// <summary>The hourglass 27840 summons the main creature 27899 of quest 12470 in the moment in which the player sees both.</summary>
    [TestCase(0, 1)]
    [TestCase(20_000, 2, Description = "that is another one")]
    public async Task WhoIsSummonedByItsCompanionPlaysItsEventOnce(int summonedAfter, int plays)
    {
        const uint hourglass = 9;
        var drafts = ScriptDrafts.Of([Draft(Entry, SmartScriptType.Creature, On(SmartEventType.JustSummoned, [], Do(SmartActionType.Emote, 5))),
            Draft((int)hourglass, SmartScriptType.Creature, On(SmartEventType.JustSummoned, [], Do(SmartActionType.Wait, summonedAfter), Do(SmartActionType.Summon, Entry) with { Target = SmartTarget.At(1, 0, 0, 0) }))]);

        var scenes = await new SmartScriptSceneReader(Substitute.For<IDatabaseProvider>(), new NoScripts(), Substitute.For<ISmartScriptDialect>())
            .Read(new SceneScripts(null, null, drafts), new SceneContent(Entry, [Entry, hourglass], []) { SummonedTogether = [hourglass] });

        Assert.That(scenes.Single().Steps.Count(s => s.Kind == SceneStepKind.Emote), Is.EqualTo(plays));
    }

    /// <summary>It walks 25 yards, 10 s, between the two moves.</summary>
    [TestCase(8, 2, true)]
    [TestCase(0, 0, true)]
    [TestCase(8, 3, false)]
    [TestCase(2, 2, false)]
    public async Task TheEventOfAnArrivalComesWhenItIsThere(int movement, int point, bool comes)
    {
        var scene = await ReadFirst(Draft(Entry, SmartScriptType.Creature,
            On(SmartEventType.AcceptedQuest, [1], Do(SmartActionType.MoveToPosition, 1) with { Target = SmartTarget.At(0, 0, 0, 0) },
                Do(SmartActionType.MoveToPosition, 2) with { Target = SmartTarget.At(25, 0, 0, 0) }),
            On(SmartEventType.MovementInform, [movement, point], Do(SmartActionType.Emote, 5))));

        Assert.That(scene.Steps.Any(s => s.Kind == SceneStepKind.Emote && s.Time == new TimeRange(8500, 11500)), Is.EqualTo(comes));
    }

    [Test]
    public async Task ARandomPhaseLetsItsTimersRun()
    {
        const int first = 2, second = 3;
        SmartEvent InPhase(int phase, int emote) => On(SmartEventType.Update, [1000, 2000, 0, 0], Do(SmartActionType.Emote, emote)) with { Phases = 1 << (phase - 1) };
        var scenes = await new SmartScriptSceneReader(Substitute.For<IDatabaseProvider>(), new NoScripts(), Substitute.For<ISmartScriptDialect>()).Read(new SceneScripts(null, null, ScriptDrafts.Of([
            Draft(Entry, SmartScriptType.Creature, On(SmartEventType.SpellHit, [9], Do(SmartActionType.Emote, 1), Do(SmartActionType.RandomPhaseOfRange, first, second)), InPhase(first, 5), InPhase(second, 6), InPhase(second + 1, 7))])),
            new SceneContent(Entry, [Entry], []));

        // (nothing begins the last phase, so it stays a scene of its own)
        Assert.That(scenes[0].Steps.Select(s => (s.Ids[0], s.Time, s.IsOptional)), Is.EqualTo(new[] { (1u, new TimeRange(0, 0), false), (5u, new TimeRange(1000, 2000), true), (6u, new TimeRange(1000, 2000), true) }));
        Assert.That(scenes, Has.Count.EqualTo(2));
    }

    [Test]
    public async Task AWalkAheadHasNoPlaceButATime()
    {
        var dialect = new AzerothSmartScriptDialect();
        var script = new SmartScript([
            On(SmartEventType.AcceptedQuest, [1], dialect.Go(new RelativeMove(25, RelativeDirection.Ahead))),
            On(SmartEventType.MovementInform, [8, 0xFFFFFE], Do(SmartActionType.Emote, 5))
        ]);
        var drafts = ScriptDrafts.Of([new SniffScriptDraft { Tool = ScriptTools.SmartScriptUpdate, Arguments = new SmartScriptDraft(Entry, SmartScriptType.Creature, script) }]);
        var steps = (await new SmartScriptSceneReader(Substitute.For<IDatabaseProvider>(), new NoScripts(), dialect).Read(new SceneScripts(null, null, drafts), new SceneContent(Entry, [Entry], [])))[0].Steps;
        Assert.That(steps.Select(s => (s.Kind, s.Relative, s.Time)), Is.EqualTo(new[] { (SceneStepKind.Move, (RelativeMove?)new RelativeMove(25, RelativeDirection.Ahead), new TimeRange(0, 0)), (SceneStepKind.Emote, null, new TimeRange(8500, 11500)) }));
    }

    [Test]
    public void OtherCoresGoAheadAndUpWithAnOffset()
    {
        var dialect = new WrathSmartScriptDialect();
        // (the core takes y as the front, x is to the right)
        Assert.That(dialect.Go(new RelativeMove(4, RelativeDirection.Ahead)).Source, Is.EqualTo(new SmartTarget(SmartTargetType.Self) { X = 0, Y = 4, Z = 0 }));
        foreach (var direction in System.Enum.GetValues<RelativeDirection>())
            Assert.That(dialect.ReadRelativeMove(dialect.Go(new RelativeMove(4, direction))), Is.EqualTo(new RelativeMove(4, direction)));
    }

    [Test]
    public async Task APathOfTheMovementHasItsOwnEventsAndSpeed()
    {
        var script = new SmartScript([
            On(SmartEventType.AcceptedQuest, [1], Do(SmartActionType.MovementPathStart, Path)),
            On(SmartEventType.WaypointReached, [2, Path], Do(SmartActionType.Emote, 6)),
            On(SmartEventType.MovementPathEnded, [0, Path], Do(SmartActionType.Emote, 5))
        ]);
        var dialect = Substitute.For<ISmartScriptDialect>();
        dialect.MovementPathOf(Arg.Any<IDatabaseProvider>(), Path).Returns([new(1, new(0, 0, 0), 0, true), new(2, new(70, 0, 0), 0, true)]);
        var drafts = ScriptDrafts.Of([new SniffScriptDraft { Tool = ScriptTools.SmartScriptUpdate, Arguments = new SmartScriptDraft(Entry, SmartScriptType.Creature, script) }]);

        var scenes = await new SmartScriptSceneReader(Substitute.For<IDatabaseProvider>(), new NoScripts(), dialect)
            .Read(new SceneScripts(null, null, drafts), new SceneContent(Entry, [Entry], []));

        var steps = scenes[0].Steps;
        Assert.That(steps.Select(s => (s.Kind, s.Runs)), Is.EquivalentTo(new[] { (SceneStepKind.Emote, (bool?)null), (SceneStepKind.Move, true) }));
        Assert.That(steps.Single(s => s.Kind == SceneStepKind.Emote).Ids, Is.EqualTo(new[] { 5u }));
    }

    private static SniffScriptDraft Draft(long id, SmartScriptType type, params SmartEvent[] events) =>
        new() { Tool = ScriptTools.SmartScriptUpdate, Arguments = new SmartScriptDraft(id, type, new SmartScript(events)) };

    private static async Task<ScriptedScene> ReadFirst(params SniffScriptDraft[] drafts) =>
        (await new SmartScriptSceneReader(Substitute.For<IDatabaseProvider>(), new NoScripts(), Substitute.For<ISmartScriptDialect>())
            .Read(new SceneScripts(null, null, ScriptDrafts.Of(drafts)), new SceneContent(Entry, [Entry], [])))[0];

    [TestCase(0, 2, LostReason.ListIsRefused)]
    [TestCase(1, 2, LostReason.None)]
    [TestCase(0, 1, LostReason.OnlyInFight)]
    public async Task AListCanBeRefusedOrStandStill(int canReplace, int timer, LostReason second)
    {
        const long list = 700;
        var call = Do(SmartActionType.CallTimedActionList, list, timer, canReplace);
        SmartAction[] calls = second == LostReason.OnlyInFight ? [call] : [call, call];
        var scene = await ReadFirst(Draft(Entry, SmartScriptType.Creature, On(SmartEventType.AcceptedQuest, [1], calls)),
            Draft(list, SmartScriptType.TimedActionList, On(SmartEventType.UpdateInCombat, [1000, 1000], Do(SmartActionType.Emote, 5))));
        Assert.That(scene.Steps[^1].Lost, Is.EqualTo(second));
    }

    [TestCase(1, LostReason.OnlyInFight)]
    [TestCase(2, LostReason.None)]
    public async Task AListInTheEventCanStandStill(int timer, LostReason expected)
    {
        var scene = await ReadFirst(Draft(Entry, SmartScriptType.Creature,
            On(SmartEventType.AcceptedQuest, [1], Do(SmartActionType.Emote, 6), Do(SmartActionType.BeginInlineActionList, timer, 0), Do(SmartActionType.Emote, 5))));
        Assert.That(scene.Steps.Select(s => s.Lost), Is.EqualTo(new[] { LostReason.None, expected }));
    }

    [Test]
    public async Task AGroupWithoutTextsIsAFailure() =>
        Assert.That((await ReadFirst(Draft(Entry, SmartScriptType.Creature, On(SmartEventType.AcceptedQuest, [1], Do(SmartActionType.Talk, 9), Do(SmartActionType.Emote, 5))))).Failures.Single().What, Does.Contain("Talk group 9"));

    [TestCase(1, 0)]
    [TestCase(2, 1)]
    public async Task ASignalWhichNobodyWaitsForIsTold(int data, int failures)
    {
        var scene = await ReadFirst(Draft(Entry, SmartScriptType.Creature,
            On(SmartEventType.AcceptedQuest, [1], Do(SmartActionType.SetData, 1, data), Do(SmartActionType.Emote, 6)), On(SmartEventType.DataSet, [1, 1], Do(SmartActionType.Emote, 5))));
        Assert.That(scene.Failures.Count(f => f.What.Contains("sends the data")), Is.EqualTo(failures));
    }

    [TestCase(1, 0)]
    [TestCase(2, 1)]
    public async Task AGameObjectCanWaitForTheSignal(int waitsFor, int failures)
    {
        const uint Pile = 190594;
        var signal = Do(SmartActionType.SetData, 0, 1) with { Source = new SmartTarget(SmartTargetType.ClosestGameObject, ScriptParameters.Create([Pile, 50])) };
        var scene = await ReadFirst(Draft(Entry, SmartScriptType.Creature, On(SmartEventType.AcceptedQuest, [1], signal, Do(SmartActionType.Emote, 6))),
            Draft(Pile, SmartScriptType.GameObject, On(SmartEventType.DataSet, [0, waitsFor], Do(SmartActionType.SetPhase, 2))));
        Assert.That(scene.Failures.Count, Is.EqualTo(failures));
    }

    [TestCase(1, 80u)]
    [TestCase(2, null, Description = "nobody was stored there")]
    public async Task WhoWasStoredActs(int stored, uint? actor)
    {
        const uint Other = 80;
        var scene = await ReadFirst(Draft(Entry, SmartScriptType.Creature, On(SmartEventType.AcceptedQuest, [1],
            Do(SmartActionType.StoreTarget, 1) with { Target = new SmartTarget(SmartTargetType.ClosestCreature, ScriptParameters.Create([Other, 100])) },
            Do(SmartActionType.Emote, 6), Do(SmartActionType.Emote, 5) with { Source = new SmartTarget(SmartTargetType.Stored, ScriptParameters.Create([stored])) })));
        Assert.That(scene.Steps.FirstOrDefault(s => s.Ids.Contains(5u))?.Entry, Is.EqualTo(actor));
    }

    [TestCase(1, 2)]
    [TestCase(2, 1)]
    public async Task TheOneWhichIsHitGoesOnWithTheScene(int waitsFor, int steps)
    {
        const uint Victim = 80;
        const long Spell = 1;
        var cast = Do(SmartActionType.Cast, Spell) with { Target = new SmartTarget(SmartTargetType.ClosestCreature, ScriptParameters.Create([Victim, 30])) };
        var scene = await ReadFirst(Draft(Entry, SmartScriptType.Creature, On(SmartEventType.RewardQuest, [5], cast)),
            Draft(Victim, SmartScriptType.Creature, On(SmartEventType.SpellHit, [waitsFor], Do(SmartActionType.Emote, 3))));
        Assert.That(scene.Steps.Count, Is.EqualTo(steps));
        Assert.That(scene.Steps[^1].Entry, Is.EqualTo(steps == 1 ? Entry : Victim));
    }

    /// <summary>The hit of the player which is in the middle of a scene is the start of the other one.</summary>
    [TestCase(false, 1)]
    [TestCase(true, 2, Description = "the script starts with something else, and answers the hit later")]
    public async Task AHitWhichStartsTheSceneIsAnsweredOnce(bool hasStart, int steps)
    {
        const uint rope = 70927;
        var hit = On(SmartEventType.SpellHit, [rope], Do(SmartActionType.Emote, 3));
        var drafts = hasStart ? Draft(Entry, SmartScriptType.Creature, On(SmartEventType.AcceptedQuest, [1], Do(SmartActionType.Emote, 16)), hit) : Draft(Entry, SmartScriptType.Creature, hit);
        SceneStep[] seen = [new() { Kind = SceneStepKind.Emote, Entry = Entry, Time = 0, Id = 16 }, new() { Kind = SceneStepKind.Emote, Entry = Entry, Time = 5000, Id = 3, Hit = new SceneHit(rope, 5000) }];
        var reader = new SmartScriptSceneReader(Substitute.For<IDatabaseProvider>(), new NoScripts(), Substitute.For<ISmartScriptDialect>());
        var scenes = await reader.Read(new SceneScripts(null, null, ScriptDrafts.Of([drafts])), new SceneContent(Entry, [Entry], []) { Steps = seen });
        Assert.That(scenes.Single().Steps.Count, Is.EqualTo(steps));
    }

    [Test]
    public async Task TimedEventsGoOnWithTheScene()
    {
        var scene = await ReadFirst(Draft(Entry, SmartScriptType.Creature,
            On(SmartEventType.AcceptedQuest, [1], Do(SmartActionType.CreateTimedEvent, 1, 2000, 3000)), On(SmartEventType.TimedEventTriggered, [1], Do(SmartActionType.Emote, 5))));
        Assert.That(scene.Steps.Single().Time, Is.EqualTo(new TimeRange(2000, 3000)));
    }

    [TestCase(true, LostReason.None)]
    [TestCase(false, LostReason.NoFighter)]
    public async Task ACreditToItselfIsForAFighter(bool toInvoker, LostReason lost)
    {
        var scene = await ReadFirst(Draft(Entry, SmartScriptType.Creature,
            On(SmartEventType.GossipSelect, [1, 0], Do(SmartActionType.CallKilledMonster, 28) with { Target = toInvoker ? new SmartTarget(SmartTargetType.Invoker) : null })));
        Assert.That(scene.Steps.Single().Lost, Is.EqualTo(lost));
    }

    [TestCase(SmartActionType.SummonObject)]
    [TestCase(SmartActionType.RespawnObject)]
    public async Task ObjectsAppearByBothActions(SmartActionType type)
    {
        const uint cask = 190643;
        var action = type == SmartActionType.SummonObject ? Do(type, cask, 60) with { Target = SmartTarget.At(1, 2, 3, 0) }
            : Do(type, 60) with { Source = new SmartTarget(SmartTargetType.GameObjectGuid, [100, cask]) };
        var step = (await ReadFirst(Draft(Entry, SmartScriptType.Creature, On(SmartEventType.GossipSelect, [1, 0], action)))).Steps.Single();
        Assert.That((step.Kind, step.Entry, step.Ids.Single()), Is.EqualTo((SceneStepKind.SummonObject, Entry, cask)));
    }

    [Test]
    public void AzerothCoreHasItsOwnRunFlag()
    {
        var dialect = new AzerothSmartScriptDialect();
        Assert.That((dialect.RunsOnPath([0]), dialect.RunsOnPath([1]), dialect.RunsOnPath([2])), Is.EqualTo(((bool?)null, (bool?)false, (bool?)true)));
    }

    [Test]
    public void WithAPlayerItSpeaksItself()
    {
        const int storedTarget = 12;
        Assert.That(new SmartTarget((SmartTargetType)storedTarget).SpeakerOf(Entry), Is.EqualTo(Entry));
        Assert.That(new SmartTarget(SmartTargetType.ClosestCreature, [9, 30]).SpeakerOf(Entry), Is.EqualTo(9));
    }

    [Test]
    public void RandomListsAreBounded()
    {
        Assert.That(Do(SmartActionType.CallRandomTimedActionList, 700, 701, 700, 0).RandomLists(), Is.EqualTo(new[] { 700, 701 }));
        Assert.That(Do(SmartActionType.CallRandomRangeTimedActionList, 700, 702).RandomLists(), Is.EqualTo(new[] { 700, 701, 702 }));
        // a digit too much
        Assert.That(Do(SmartActionType.CallRandomRangeTimedActionList, 700, 7002000).RandomLists().Count(), Is.LessThan(100));
        Assert.That(Do(SmartActionType.CallRandomRangeTimedActionList, 700, 0).RandomLists(), Is.Empty);
    }

    [Test]
    public async Task ASignalStartsTheScriptOfTheSpawn()
    {
        const uint guard = 9, spawn = 900;
        SniffScriptDraft Script(long entryOrGuid, params SmartEvent[] events) => new() { Tool = ScriptTools.SmartScriptUpdate, Arguments = new SmartScriptDraft(entryOrGuid, SmartScriptType.Creature, new SmartScript(events)) };
        var signal = Do(SmartActionType.SetData, 1, 1) with { Source = new SmartTarget(SmartTargetType.CreatureGuid, [spawn, guard]) };
        var drafts = ScriptDrafts.Of([
            Script(Entry, On(SmartEventType.AcceptedQuest, [1], signal)),
            Script(guard, On(SmartEventType.DataSet, [1, 1], Do(SmartActionType.Emote, 5))),
            Script(-spawn, On(SmartEventType.DataSet, [1, 1], Do(SmartActionType.Emote, 6)))
        ]);

        var scenes = await new SmartScriptSceneReader(Substitute.For<IDatabaseProvider>(), new NoScripts(), Substitute.For<ISmartScriptDialect>())
            .Read(new SceneScripts(null, null, drafts), new SceneContent(Entry, [Entry], []));

        var step = scenes.Single().Steps.Single();
        Assert.That((step.Entry, step.Ids.Single()), Is.EqualTo((guard, 6u)));
    }

    [Test]
    public async Task ACreditIsGivenByTheOneWithTheScript()
    {
        const uint credit = 28;
        var script = new SmartScript([On(SmartEventType.AcceptedQuest, [1], Do(SmartActionType.CallKilledMonster, credit) with { Source = new SmartTarget(SmartTargetType.Invoker) })]);
        var drafts = ScriptDrafts.Of([new SniffScriptDraft { Tool = ScriptTools.SmartScriptUpdate, Arguments = new SmartScriptDraft(Entry, SmartScriptType.Creature, script) }]);

        var scenes = await new SmartScriptSceneReader(Substitute.For<IDatabaseProvider>(), new NoScripts(), Substitute.For<ISmartScriptDialect>())
            .Read(new SceneScripts(null, null, drafts), new SceneContent(Entry, [Entry], []));

        var step = scenes.Single().Steps.Single();
        Assert.That((step.Kind, step.Entry, step.Ids.Single()), Is.EqualTo((SceneStepKind.KillCredit, Entry, credit)));
    }

    [Test]
    public async Task ASummonedCreatureWalksFromWhereItWasSummoned()
    {
        const uint summoned = 9;
        var summon = Do(SmartActionType.Summon, summoned) with { Target = new SmartTarget(SmartTargetType.Position) { X = 1000, Y = 0, Z = 0 } };
        var dialect = Substitute.For<ISmartScriptDialect>();
        dialect.PathOf(Arg.Any<IDatabaseProvider>(), Path).Returns([new(1, new(1000, 0, 0), 0), new(2, new(1025, 0, 0), 0)]);
        // it is replaced before it goes anywhere
        dialect.PathOf(Arg.Any<IDatabaseProvider>(), OtherPath).Returns([new(1, new(9000, 0, 0), 0)]);
        var drafts = ScriptDrafts.Of([
            new SniffScriptDraft { Tool = ScriptTools.SmartScriptUpdate, Arguments = new SmartScriptDraft(Entry, SmartScriptType.Creature, new SmartScript([On(SmartEventType.AcceptedQuest, [1], summon)])) },
            new SniffScriptDraft { Tool = ScriptTools.SmartScriptUpdate, Arguments = new SmartScriptDraft(summoned, SmartScriptType.Creature, new SmartScript([
                On(SmartEventType.JustSummoned, [], Do(SmartActionType.WaypointStart, 0, OtherPath)), On(SmartEventType.JustSummoned, [], Do(SmartActionType.WaypointStart, 0, Path))
            ])) }
        ]);

        var scenes = await new SmartScriptSceneReader(Substitute.For<IDatabaseProvider>(), new NoScripts(), dialect)
            .Read(new SceneScripts(null, null, drafts), new SceneContent(Entry, [Entry], []));

        Assert.That(scenes.Single().Steps.Single(s => s.Kind == SceneStepKind.Move).Arrival.Max, Is.LessThan(20000));
    }
}
