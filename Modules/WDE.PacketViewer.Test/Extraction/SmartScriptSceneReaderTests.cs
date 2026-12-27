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

public class SmartScriptSceneReaderTests
{
    private const uint Entry = 7;
    private const int Path = 70;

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
}
