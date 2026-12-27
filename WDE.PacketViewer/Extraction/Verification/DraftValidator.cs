using System.Collections.Generic;
using System.ComponentModel;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using WDE.Common.Managers;
using WDE.Common.Services.Mcp;
using WDE.PacketViewer.Extraction.Drafts.Models;

namespace WDE.PacketViewer.Extraction.Verification;

/// <summary>What the editor finds wrong in a draft, no matter what the sniff shows.</summary>
public sealed class DraftProblem
{
    [Description("The index of the draft in 'drafts', from 0")]
    public required int Draft { get; init; }
    public required string Tool { get; init; }
    [Description("true = the tool refuses the draft, nothing of it can be saved")]
    public required bool IsRejected { get; init; }
    public required string Message { get; init; }
}

/// <summary>Asks the script editor of the core about scripts which are not saved yet.</summary>
public static class DraftValidator
{
    private readonly record struct Problem([property: JsonConverter(typeof(JsonStringEnumConverter<DiagnosticSeverity>))] DiagnosticSeverity Severity, string Message);

    private sealed record Answer(IReadOnlyList<Problem>? Problems);

    /// <summary>Errors, and the warnings which no other draft can be the answer to: it can add e.g. the text or the path.</summary>
    public static async Task<IReadOnlyList<DraftProblem>> Validate(IMcpToolCaller tools, ScriptDrafts drafts, CancellationToken token)
    {
        var result = new List<DraftProblem>();
        for (int i = 0; i < drafts.All.Count; ++i)
        {
            var (tool, arguments) = drafts.All[i];
            if (!ScriptTools.IsUpdate(tool) || ScriptTools.ValidateOf(tool) is var validate && !tools.Has(validate))
                continue;
            try
            {
                foreach (var problem in Read(await tools.Call(validate, arguments, token)))
                    if (problem.Severity is DiagnosticSeverity.Critical or DiagnosticSeverity.Error || problem.Severity == DiagnosticSeverity.Warning && drafts.All.Count == 1)
                        result.Add(new DraftProblem { Draft = i, Tool = tool, IsRejected = false, Message = problem.Message });
            }
            catch (McpToolException e)
            {
                result.Add(new DraftProblem { Draft = i, Tool = tool, IsRejected = true, Message = e.Message });
            }
        }
        return result;
    }

    /// <summary>Some tools return the problems alone, others with more about the script.</summary>
    private static IReadOnlyList<Problem> Read(string answer)
    {
        var json = DraftJson.Read<JsonElement>(answer);
        return json.ValueKind == JsonValueKind.Array ? DraftJson.Read<List<Problem>>(json) : DraftJson.Read<Answer>(json).Problems ?? [];
    }
}
