using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using WDE.Common.Database;
using WDE.Common.Services.Mcp;
using WDE.PacketViewer.Extraction.Drafts;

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
            Rows.TryGetValue((long)JObject.FromObject(arguments)["id"]!, out var rows) ? Task.FromResult("{\"rows\": " + rows + "}") : throw new McpToolException("no script");
    }

    private static async Task<long> RelayOfNewScene(params (long id, string rows)[] open)
    {
        var tools = new OpenRelays();
        foreach (var (id, rows) in open)
            tools.Rows[id] = rows;
        var writer = new MangosScriptDraftWriter(DispatchProxy.Create<IDatabaseProvider, SmartScriptDraftWriterTests.EmptyDatabase>(), DispatchProxy.Create<IMySqlExecutor, NoRows>(), tools);
        var step = new SceneStep { Kind = SceneStepKind.Emote, Entry = 7, Time = 0, Id = 5 };
        var drafts = await writer.Scene(7, new[] { step }, null, null, new List<string>());
        return (long)JObject.FromObject(drafts.Single().Arguments)["id"]!;
    }

    [Test]
    public async Task SceneDoesNotTakeTheRelayOfAnotherUnsavedOne()
    {
        Assert.That(await RelayOfNewScene(), Is.EqualTo(700));
        Assert.That(await RelayOfNewScene((700, "[{}]"), (701, "[{}]")), Is.EqualTo(702));
        Assert.That(await RelayOfNewScene((700, "[]")), Is.EqualTo(700), "a new script without steps is free");
    }
}
