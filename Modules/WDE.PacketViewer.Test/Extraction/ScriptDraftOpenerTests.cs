using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using NSubstitute;
using NUnit.Framework;
using WDE.Common.Managers;
using WDE.Common.Services.Mcp;
using WDE.PacketViewer.Extraction;
using WDE.PacketViewer.Extraction.Movement;
using WDE.PacketViewer.Extraction.Drafts;
using WDE.PacketViewer.Extraction.Drafts.Models;

namespace WDE.PacketViewer.Test.Extraction;

public class ScriptDraftOpenerTests
{
    private static string Ids(JsonObject draft) => string.Join(" ", draft["script"]!["events"]!.AsArray().Select(e => (int)e!["id"]!));

    [Test]
    public void DraftGoesAfterTheExistingEvents()
    {
        var draft = JsonNode.Parse("""{"entryOrGuid": 1, "script": {"events": [{"id": 8}, {"id": 9}]}}""")!.AsObject();

        ScriptDraftOpener.AddTo(JsonNode.Parse("""[{"id": 1}, {"id": 2}]""")!.AsArray(), draft);

        Assert.That(Ids(draft), Is.EqualTo("1 2 8 9"));
        ScriptDraftOpener.AddTo(null, draft);
        Assert.That(Ids(draft), Is.EqualTo("1 2 8 9"));
    }

    private sealed class Tools : IMcpToolCaller
    {
        public List<string> Calls { get; } = new();
        public bool Has(string tool) => true;

        public Task<string> Call(string tool, object arguments, CancellationToken token = default)
        {
            Calls.Add($"{tool} {JsonSerializer.Serialize(arguments, new JsonSerializerOptions(JsonSerializerDefaults.Web))}");
            return Task.FromResult(tool switch
            {
                ScriptTools.SniffSceneDraft => """{"notes": [], "drafts": [{"tool": "table_change", "arguments": {"table": "waypoints"}}, {"tool": "smart_script_update", "arguments": {"entryOrGuid": 7, "script": {"events": [{"id": 38}]}}}]}""",
                ScriptTools.TableChange => """{"sql": " INSERT ", "executed": false}""",
                _ => "{}"
            });
        }
    }

    [Test]
    public async Task ASceneIsDraftedAndItsScriptsAreOpened()
    {
        var tools = new Tools();
        var document = Substitute.For<ISolutionItemDocument>();
        document.IsLoading.Returns(false);
        var documents = Substitute.For<IDocumentManager>();
        documents.ActiveDocument.Returns(document);
        var candidate = new SniffCandidate { Id = "scene:1", Kind = "scene", Title = "", Confidence = ExtractionConfidence.High, Scene = new SniffSceneRange(0, 5, 9, ["a"]) };

        var sql = await new ScriptDraftOpener(tools, documents).Open(candidate, 3);

        Assert.That(sql.Trim(), Is.EqualTo("INSERT"));
        Assert.That(tools.Calls, Is.EqualTo(new[]
        {
            """sniff_scene_draft {"documentIndex":3,"fromPacket":5,"toPacket":9,"actors":["a"]}""", """table_change {"table":"waypoints"}""",
            """smart_script_open {"entryOrGuid":7}""", """smart_script_update {"entryOrGuid":7,"script":{"events":[{"id":38}]}}"""
        }));
    }
}
