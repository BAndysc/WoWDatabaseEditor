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

    [Test]
    public async Task ACastWhichSummonsStartsTheScriptOfTheSummon()
    {
        const uint spell = 50, summon = Entry + 1;
        var spells = Substitute.For<IDbcSpellService>();
        spells.Exists(spell).Returns(true);
        spells.GetSpellEffectsCount(spell).Returns(1);
        spells.GetSpellEffectType(spell, 0).Returns(SpellEffectType.Summon);
        spells.GetSpellEffectMiscValueA(spell, 0).Returns(summon);
        SniffScriptDraft Draft(uint entry, SmartEvent e) => new() { Tool = ScriptTools.SmartScriptUpdate, Arguments = new SmartScriptDraft(entry, SmartScriptType.Creature, new SmartScript([e])) };
        var drafts = ScriptDrafts.Of([Draft(Entry, On(SmartEventType.AcceptedQuest, [1], Do(SmartActionType.Cast, spell))), Draft(summon, On(SmartEventType.Respawn, [], Do(SmartActionType.Emote, 5)))]);

        var scenes = await new SmartScriptSceneReader(Substitute.For<IDatabaseProvider>(), new NoScripts(), Substitute.For<ISmartScriptDialect>())
            .Read(new SceneScripts(null, null, drafts), new SceneContent(Entry, [Entry, summon], []) { Spells = spells });

        Assert.That(scenes.Single().Steps.Select(s => (s.Entry, s.Kind)), Is.EqualTo(new[] { (Entry, SceneStepKind.Cast), (summon, SceneStepKind.Emote) }));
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
        var drafts = ScriptDrafts.Of([new SniffScriptDraft { Tool = ScriptTools.SmartScriptUpdate, Arguments = new SmartScriptDraft(Entry, SmartScriptType.Creature, script) }]);

        var scenes = await new SmartScriptSceneReader(Substitute.For<IDatabaseProvider>(), new NoScripts(), dialect)
            .Read(new SceneScripts(null, null, drafts), new SceneContent(Entry, [Entry], []));

        var walk = scenes.Single().Steps.Single(s => s.Route != null);
        Assert.That((walk.Runs, walk.Route![0]), Is.EqualTo(((bool?)true, new ScenePosition(0, 0, 0))));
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
