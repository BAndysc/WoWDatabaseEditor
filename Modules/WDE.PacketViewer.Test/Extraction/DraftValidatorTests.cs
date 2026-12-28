using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;
using WDE.Common.Services.Mcp;
using WDE.PacketViewer.Extraction.Drafts.Models;
using WDE.PacketViewer.Extraction.Verification;

namespace WDE.PacketViewer.Test.Extraction;

public class DraftValidatorTests
{
    private sealed class Editor(IReadOnlyDictionary<string, string> answers) : IMcpToolCaller
    {
        public bool Has(string tool) => answers.ContainsKey(tool);

        public Task<string> Call(string tool, object arguments, CancellationToken token = default) => answers[tool].Length > 0 ? Task.FromResult(answers[tool]) : throw new McpToolException("no such action");
    }

    private static ScriptDrafts Drafts(params string[] tools) => new([.. tools.Select(t => new ToolCall(t, JsonSerializer.SerializeToElement(new { })))]);

    [Test]
    public async Task OnlyErrorsAreReported()
    {
        var editor = new Editor(new Dictionary<string, string>
        {
            ["smart_script_validate"] = """{"fromOpenDocument":false,"problems":[{"severity":"Warning","message":"no text","line":1},{"severity":"Error","message":"no spell","line":2}]}""",
            ["dbscript_validate"] = """[{"stepIndex":0,"step":"x","severity":"Critical","message":"no buddy"}]"""
        });
        var problems = await DraftValidator.Validate(editor, Drafts(ScriptTools.TableChange, ScriptTools.SmartScriptUpdate, ScriptTools.DbScriptUpdate, ScriptTools.EventAiUpdate), default);
        Assert.That(problems.Select(p => (p.Draft, p.Tool, p.IsRejected, p.Message)), Is.EqualTo(new[]
        {
            (1, ScriptTools.SmartScriptUpdate, false, "no spell"), (2, ScriptTools.DbScriptUpdate, false, "no buddy")
        }));
    }

    [Test]
    public async Task ARefusedDraftIsAProblem()
    {
        var problem = (await DraftValidator.Validate(new Editor(new Dictionary<string, string> { ["eventai_validate"] = "" }), Drafts(ScriptTools.EventAiUpdate), default)).Single();
        Assert.That((problem.IsRejected, problem.Message), Is.EqualTo((true, "no such action")));
    }
}
