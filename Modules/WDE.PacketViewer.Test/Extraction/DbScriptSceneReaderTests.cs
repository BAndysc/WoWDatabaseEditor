using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using NSubstitute;
using NUnit.Framework;
using WDE.Common.Database;
using WDE.Common.Services.Mcp;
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
        public bool Has(string tool) => tool == ScriptTools.DbScriptGet;
        public Task<string> Call(string tool, object arguments, CancellationToken token = default) =>
            Rows.TryGetValue((DbScriptReference)arguments, out var rows) ? Task.FromResult($$"""{"rows": [{{rows}}]}""") : throw new McpNotFoundException("no script");
    }

    private static IDatabaseSelectResult Table(params object[][] rows)
    {
        var result = Substitute.For<IDatabaseSelectResult>();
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

    [Test]
    public void AMissingScriptIsNotAnEmptyOne()
    {
        var tools = new Scripts { Rows = { [new DbScriptReference(DbScriptTable.Event, 1)] = "" } };
        var reader = new DbScriptSceneReader(Substitute.For<IDatabaseProvider>(), Substitute.For<IMySqlExecutor>(), tools, []);
        Task Read(long id) => reader.Read(new SceneScripts(new DbScriptReference(DbScriptTable.Event, id), null, ScriptDrafts.None), new SceneContent(Entry, [Entry], []));
        Assert.That(() => Read(1), Throws.TypeOf<McpToolException>().With.Message.Contains("no steps"));
        Assert.That(() => Read(2), Throws.TypeOf<McpToolException>().With.Message.Contains("does not exist"));
    }
}
