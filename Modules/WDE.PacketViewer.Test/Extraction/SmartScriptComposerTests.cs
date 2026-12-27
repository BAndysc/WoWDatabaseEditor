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
        composer = new SmartScriptComposer(tools);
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
        var (drafts, kept) = await composer.KeepExisting([Draft(SmartScriptType.Creature, NewBolt), Draft(SmartScriptType.TimedActionList, NewBolt)]);

        Assert.That(drafts.Select(d => EventsOf(d).Count), Is.EqualTo(new[] { 2, 1 }));
        Assert.That(kept, Is.EqualTo(new[] { new KeptEvents(1, 1) }));
        Assert.That(EventsOf(drafts[0])[0]!["readable"], Is.Null);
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

    [TestCase(true, 5)]
    [TestCase(false, (int)SmartTargetType.Victim)]
    public async Task TheTargetOfTheReplacedEventCanBeKept(bool keepsTarget, int target)
    {
        var plan = new MergePlan([new TakenEvent(0, 0, [], "why", keepsTarget)], []);

        var e = EventsOf((await composer.Merge(1, [Draft(SmartScriptType.Creature, Bolt)], plan)).Single()).Single()!;

        Assert.That((int)e["actions"]![0]!["target"]!["id"]!, Is.EqualTo(target));
    }
}
