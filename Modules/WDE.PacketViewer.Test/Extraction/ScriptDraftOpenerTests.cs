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

    /// <param name="eventId">of the only event of the script, null = there is no script</param>
    private sealed class Tools(int? eventId = 0) : IMcpToolCaller
    {
        public List<string> Calls { get; } = new();
        public bool Has(string tool) => true;

        public Task<string> Call(string tool, object arguments, CancellationToken token = default)
        {
            Calls.Add($"{tool} {JsonSerializer.Serialize(arguments, new JsonSerializerOptions(JsonSerializerDefaults.Web))}");
            if (tool == ScriptTools.SmartScriptGet && eventId == null)
                throw new McpToolException("No script");
            return Task.FromResult(tool switch
            {
                ScriptTools.SniffSceneDraft => """{"notes": ["Check the start"], "openQuestions": ["what starts it?"], "doNotApply": "It is there already", "existing": {"script": "Creature 7", "missing": [], "correctedWaits": {"changes": ["event 1 waits 4 s"], "drafts": [{"tool": "smart_script_update", "arguments": {"entryOrGuid": 700, "script": {"events": []}}}]}}, "drafts": [{"tool": "table_change", "arguments": {"table": "waypoints"}}, {"tool": "smart_script_update", "arguments": {"entryOrGuid": 7, "script": {"events": [{"id": 38}]}}}]}""",
                ScriptTools.TableChange => """{"sql": " INSERT ", "executed": false}""",
                ScriptTools.SmartScriptGet => $$$"""{"script": {"events": [{"id": {{{eventId}}}}]}}""",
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

        var (sql, notes) = (await new ScriptDraftOpener(tools, new ScriptToolClient(tools), documents).Open(candidate, 3, _ => Task.FromResult(DraftChoice.DraftAnyway)))!.Value;

        Assert.That(sql.Trim(), Is.EqualTo("INSERT"));
        Assert.That(notes, Is.EqualTo(new[] { DraftQuestion.Of("It is there already"), DraftQuestion.Of("what starts it?"), "Check the start" }));
        Assert.That(tools.Calls, Is.EqualTo(new[]
        {
            """sniff_scene_draft {"documentIndex":3,"fromPacket":5,"toPacket":9,"actors":["a"],"draftsAnyway":true}""", """smart_script_get {"entryOrGuid":7}""", """table_change {"table":"waypoints"}""",
            """smart_script_open {"entryOrGuid":7}""", """smart_script_update {"entryOrGuid":7,"script":{"events":[{"id":38}]}}"""
        }));
    }

    private const string OpensScript = """smart_script_open {"entryOrGuid":7}""";

    [TestCase(DraftChoice.Nothing)]
    [TestCase(DraftChoice.ExistingScripts, OpensScript)]
    [TestCase(DraftChoice.CorrectedScripts, OpensScript, """smart_script_open {"entryOrGuid":700}""", """smart_script_update {"entryOrGuid":700,"script":{"events":[]}}""")]
    public async Task TheScriptWhichPlaysTheSceneIsOpenedInsteadOfTheDraft(DraftChoice choice, params string[] expected)
    {
        var tools = new Tools(5);
        var document = Substitute.For<ISolutionItemDocument>();
        document.IsLoading.Returns(false);
        var documents = Substitute.For<IDocumentManager>();
        documents.ActiveDocument.Returns(document);
        var candidate = new SniffCandidate { Id = "scene:1", Kind = "scene", Title = "", Confidence = ExtractionConfidence.High, Scene = new SniffSceneRange(0, 5, 9, ["a"]) };
        var asked = new List<DraftObjection>();

        var opened = await new ScriptDraftOpener(tools, new ScriptToolClient(tools), documents).Open(candidate, 3, objection =>
        {
            asked.Add(objection);
            return Task.FromResult(choice);
        });

        var question = asked.Single();
        Assert.That((question.Why, question.HasScripts, question.Corrections.Single()), Is.EqualTo(("It is there already", true, "event 1 waits 4 s")));
        Assert.That(opened == null, Is.EqualTo(choice == DraftChoice.Nothing));
        Assert.That(tools.Calls.Where(c => !c.StartsWith(ScriptTools.SniffSceneDraft) && !c.StartsWith(ScriptTools.SmartScriptGet)), Is.EqualTo(expected));
    }

    [Test]
    public async Task AWholeScriptReplacesTheEventsOfTheEditor()
    {
        var tools = new Tools(5);
        var document = Substitute.For<ISolutionItemDocument>();
        document.IsLoading.Returns(false);
        var documents = Substitute.For<IDocumentManager>();
        documents.ActiveDocument.Returns(document);
        var candidate = new SniffCandidate { Id = "script:7", Kind = "scriptfix", Title = "", Confidence = ExtractionConfidence.High, HasWholeScripts = true, Drafts = [Script] };

        await new ScriptDraftOpener(tools, new ScriptToolClient(tools), documents).Open(candidate, 3, _ => throw new AssertionException("Nothing to ask"));

        Assert.That(tools.Calls, Is.EqualTo(new[] { """smart_script_open {"entryOrGuid":7}""", """smart_script_update {"entryOrGuid":7,"script":{"events":[]}}""" }));
    }

    private static SniffScriptDraft Script => new() { Tool = ScriptTools.SmartScriptUpdate, Arguments = new { EntryOrGuid = 7, Script = new { Events = System.Array.Empty<int>() } } };

    [Test]
    public async Task ThePreviewNeverChangesAnOpenDocument()
    {
        var tools = new Tools();
        await new ScriptToolClient(tools).SqlOf([Script]);
        Assert.That(tools.Calls, Is.EqualTo(new[] { """smart_script_update {"entryOrGuid":7,"script":{"events":[]},"onlySql":true}""" }));
    }

    [Test]
    public async Task ANewScriptIsAChange()
    {
        var before = await new ScriptToolClient(new Tools(null)).ScriptsOf([Script]);
        Assert.That(await new ScriptToolClient(new Tools(null)).ScriptsOf([Script]), Is.EqualTo(before));
        Assert.That(await new ScriptToolClient(new Tools(1)).ScriptsOf([Script]), Is.Not.EqualTo(before));
    }

    [Test]
    public async Task AChangeOfTheScriptIsSeen()
    {
        var before = await new ScriptToolClient(new Tools(1)).ScriptsOf([Script]);
        Assert.That(await new ScriptToolClient(new Tools(1)).ScriptsOf([Script]), Is.EqualTo(before));
        Assert.That(await new ScriptToolClient(new Tools(2)).ScriptsOf([Script]), Is.Not.EqualTo(before));
    }
}
