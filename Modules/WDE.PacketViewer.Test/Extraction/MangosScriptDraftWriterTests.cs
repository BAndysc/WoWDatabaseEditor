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

    private static MangosScriptDraftWriter Writer(IMcpToolCaller tools) =>
        new(DispatchProxy.Create<IDatabaseProvider, SmartScriptDraftWriterTests.EmptyDatabase>(), DispatchProxy.Create<IMySqlExecutor, NoRows>(), tools);

    private static string Events(SniffScriptDraft draft) => string.Join("; ", JObject.FromObject(draft.Arguments).SelectTokens("script.events[*]").Select(e =>
        $"{e["id"]} {e["flags"] ?? 0} [{Values(e["params"])}] {string.Join(", ", e["actions"]!.Select(a => $"{a["id"]}({Values(a["params"])})"))}"));
    private static string Values(JToken? parameters) => string.Join(" ", parameters?.Select(p => p["value"]) ?? Enumerable.Empty<JToken?>());

    [Test]
    public async Task RelaysCastOnAnotherCreature()
    {
        AmbientAction Cast(uint spell, bool needsTarget) => new() { Spell = spell, Emotes = new List<uint>(), TargetEntry = 9, NeedsTarget = needsTarget, RepeatMin = 1000, RepeatMax = 2000 };

        var drafts = await Writer(new OpenRelays()).Ambient(7, new[] { Cast(10, true), Cast(11, false), Cast(12, true) });

        Assert.That(drafts.Select(d => d.Tool), Is.EqualTo(new[] { "dbscript_update", "dbscript_update", "eventai_update" }));
        Assert.That(drafts.Take(2).Select(d => (long)JObject.FromObject(d.Arguments)["id"]!), Is.EqualTo(new[] { 700, 701 }));
        Assert.That((int)JObject.FromObject(drafts[1].Arguments).SelectToken("rows[0].params[0].value")!, Is.EqualTo(12));
        Assert.That(Events(drafts[2]), Is.EqualTo("1 1 [1000 2000 1000 2000] 53(700 0); 1 1 [1000 2000 1000 2000] 11(11 0 0); 1 1 [1000 2000 1000 2000] 53(701 0)"));
    }

    [Test]
    public void CombatEvents()
    {
        var draft = Writer(new OpenRelays()).Combat(7, new[]
        {
            new CombatSpell { Spell = 1, Cast = CombatCast.Range, RangeMax = 40, RepeatMin = 2000, RepeatMax = 3000, IsMainSpell = true },
            new CombatSpell { Spell = 2, Cast = CombatCast.LowHealth, Target = CombatTarget.Self, HealthPct = 30 },
            new CombatSpell { Spell = 3, Cast = CombatCast.HurtFriend, Target = CombatTarget.Friend, HealthPct = 60, RepeatMin = 9000, RepeatMax = 12000 },
            new CombatSpell { Spell = 4, Cast = CombatCast.FriendWithoutBuff, Target = CombatTarget.Friend, RepeatMin = 9000, RepeatMax = 12000 }
        });

        Assert.That(Events(draft), Is.EqualTo("4 0 [] 57(2 35); 9 1025 [0 40 2000 3000] 11(1 1 256); 2 1024 [30 0 0 0] 11(2 0 0); " +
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
