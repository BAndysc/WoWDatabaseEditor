using System.Linq;
using System.Reflection;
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

public class EventAiComposerTests
{
    internal static EventAiComposer Composer(IMcpToolCaller tools) =>
        new(tools, Substitute.For<ICachedDatabaseProvider>(), DispatchProxy.Create<IMySqlExecutor, MangosScriptDraftWriterTests.NoRows>(), Substitute.For<IDbcSpellService>());

    private const uint Creature = 7, Bark = 100, Relay = 700;

    /// <summary>The creature gives the credit when the spell hits it, turns and despawns. The scene does the same.</summary>
    [TestCase(Bark, Creature, 0, Description = "the credit would come twice")]
    [TestCase(Bark + 1, Creature, 1, Description = "another spell")]
    [TestCase(Bark, Creature + 1, 1, Description = "another credit")]
    public async Task AnEventWhichDoesTheSameAsTheSceneIsReplaced(uint spell, uint credit, int kept)
    {
        var tools = Substitute.For<IMcpToolCaller>();
        tools.Call(default!, default!).ReturnsForAnyArgs($$$"""
            {"script": {"events": [{"id": {{{(int)EventAiEventType.SpellHit}}}, "params": [{"index": 0, "value": {{{spell}}}}], "actions": [
                {"id": {{{(int)EventAiActionType.KillCredit}}}, "params": [{"index": 0, "value": {{{credit}}}}]},
                {"id": {{{(int)EventAiActionType.SetFacing}}}, "params": [{"index": 0, "value": 7}]},
                {"id": {{{(int)EventAiActionType.Despawn}}}, "params": [{"index": 0, "value": 2000}]}]}]}}
            """);
        var starts = new SniffScriptDraft
        {
            Tool = ScriptTools.EventAiUpdate,
            Arguments = new EventAiDraft(Creature, new EventAiScript([new EventAiEvent { Id = EventAiEventType.SpellHit, Params = [Bark], Actions = [new EventAiAction(EventAiActionType.StartRelayScript, [Relay])] }]))
        };
        var scene = new SniffScriptDraft
        {
            Tool = ScriptTools.DbScriptUpdate,
            Arguments = new DbScriptDraft(DbScriptTable.Relay, Relay, [Row(DbScriptCommand.Face), Row(DbScriptCommand.KillCredit, (DbScriptParameters.Creature, Creature)), Row(DbScriptCommand.Despawn)])
        };

        var (drafts, events, _) = await Composer(tools).KeepExisting([scene, starts]);

        Assert.That(events, Is.EqualTo(new[] { new KeptEvents(Creature, kept, 1 - kept) { InSameMoment = kept == 1 && spell == Bark ? 0 : null } }));
        Assert.That(drafts[1].ToJson()["script"]!["events"]!.AsArray(), Has.Count.EqualTo(1 + kept));
    }

    /// <summary>The user's script stays, and the plan takes the event of the draft or not.</summary>
    [TestCase(true, 2)]
    [TestCase(false, 1, Description = "nothing would start the relay")]
    public async Task ARelayOnlyComesWithTheEventWhichStartsIt(bool isTaken, int drafts)
    {
        var tools = Substitute.For<IMcpToolCaller>();
        tools.Call(default!, default!).ReturnsForAnyArgs("{\"script\": {\"events\": []}}");
        var merged = await Composer(tools).Merge(Creature,
        [
            MangosDrafts.DbScript(DbScriptTable.Relay, Relay, [Row(DbScriptCommand.Face)]),
            MangosDrafts.EventStartsRelay(Creature, Relay, EventAiEventType.SpellHit, EventAiEventFlags.Repeatable, [Bark])
        ], new MergePlan(isTaken ? [new TakenEvent(0, null, [], "")] : [], []));
        Assert.That(merged, Has.Count.EqualTo(drafts));
    }

    private static DbScriptRow Row(DbScriptCommand command, params (string Name, double Value)[] parameters) => new()
    {
        Kind = DbScriptRowKind.Step, Command = command, Source = DbScriptObject.OriginalTarget, Target = DbScriptObject.OriginalTarget,
        Params = [.. parameters.Select(p => new DbScriptParameter(p.Name, p.Value))]
    };
}
