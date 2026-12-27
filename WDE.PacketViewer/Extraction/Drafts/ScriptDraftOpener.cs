using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using WDE.Common.Managers;
using WDE.Common.Services.Mcp;
using WDE.Module.Attributes;

namespace WDE.PacketViewer.Extraction.Drafts;

/// <summary>Opens the script editor of the core with a draft added to what the script has already. Nothing is saved, and
/// one undo takes the draft away.</summary>
[UniqueProvider]
public interface IScriptDraftOpener
{
    bool CanOpen(SniffCandidate candidate);
    /// <param name="candidate">a candidate with a draft or a scene</param>
    /// <param name="documentIndex">the document with the sniff of the scene</param>
    /// <returns>the SQL of what is no script: the texts of a scene. Empty = nothing</returns>
    /// <exception cref="McpToolException">the editor did not take the draft</exception>
    Task<string> Open(SniffCandidate candidate, int documentIndex);
}

[AutoRegister]
[SingleInstance]
public class ScriptDraftOpener : IScriptDraftOpener
{
    private const string Update = "_update";
    private const string SceneTool = "sniff_scene_draft";
    private static readonly TimeSpan LoadingPatience = TimeSpan.FromSeconds(20);

    private readonly IMcpToolCaller tools;
    private readonly IDocumentManager documentManager;

    public ScriptDraftOpener(IMcpToolCaller tools, IDocumentManager documentManager)
    {
        this.tools = tools;
        this.documentManager = documentManager;
    }

    public bool CanOpen(SniffCandidate candidate) => candidate.Scene != null ? tools.Has(SceneTool) : candidate.Draft is { } draft && tools.Has(OtherTool(draft.Tool, "_open"));

    public async Task<string> Open(SniffCandidate candidate, int documentIndex)
    {
        if (candidate.Draft is { } single)
        {
            await Open(single.Tool, JsonSerializer.SerializeToNode(single.Arguments, single.Arguments.GetType())!.AsObject());
            return "";
        }
        if (candidate.Scene is not { } scene)
            return "";
        var answer = await tools.Call(SceneTool, new { documentIndex, scene.FromPacket, scene.ToPacket, scene.Actors });
        var sql = new StringBuilder();
        foreach (var draft in JsonNode.Parse(answer)!["drafts"]!.AsArray())
        {
            var tool = (string)draft!["tool"]!;
            var arguments = draft["arguments"]!.AsObject();
            if (tool.EndsWith(Update))
                await Open(tool, arguments);
            else // without 'execute' it only answers with the SQL
                sql.AppendLine(((string?)JsonNode.Parse(await tools.Call(tool, arguments))!["sql"])?.Trim());
        }
        return sql.ToString();
    }

    private async Task Open(string tool, JsonObject arguments)
    {
        var script = new JsonObject(arguments.Where(a => a.Key is not ("script" or "rows")).Select(a => new KeyValuePair<string, JsonNode?>(a.Key, a.Value?.DeepClone())));

        await tools.Call(OtherTool(tool, "_open"), script);
        // the document becomes active, its script comes later
        for (var start = Environment.TickCount64; documentManager.ActiveDocument is not ISolutionItemDocument { IsLoading: false };)
        {
            if (Environment.TickCount64 - start > LoadingPatience.TotalMilliseconds)
                throw new McpToolException("The script takes too long to load, try again when it is there.");
            await Task.Delay(50);
        }

        var current = JsonNode.Parse(await tools.Call(OtherTool(tool, "_get"), script))!.AsObject();
        AddTo(Lines(current), arguments);
        await tools.Call(tool, arguments);
    }

    /// <summary>The draft goes after what is there: an update replaces the whole script.</summary>
    public static void AddTo(JsonArray? existing, JsonObject draft)
    {
        var lines = Lines(draft)!;
        for (int i = 0; i < (existing?.Count ?? 0); ++i)
            lines.Insert(i, existing![i]?.DeepClone());
    }

    // events of the AI scripts, rows of the dbscripts
    private static JsonArray? Lines(JsonObject json) => (json["script"]?["events"] ?? json["events"] ?? json["rows"]) as JsonArray;

    private static string OtherTool(string tool, string suffix) => tool[..^Update.Length] + suffix;
}
