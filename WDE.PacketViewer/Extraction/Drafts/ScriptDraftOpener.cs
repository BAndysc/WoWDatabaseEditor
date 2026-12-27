using System;
using System.Collections.Generic;
using System.Linq;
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
    bool CanOpen(SniffScriptDraft draft);
    /// <exception cref="McpToolException">the editor did not take the draft</exception>
    Task Open(SniffScriptDraft draft);
}

[AutoRegister]
[SingleInstance]
public class ScriptDraftOpener : IScriptDraftOpener
{
    private const string Update = "_update";
    private static readonly TimeSpan LoadingPatience = TimeSpan.FromSeconds(20);

    private readonly IMcpToolCaller tools;
    private readonly IDocumentManager documentManager;

    public ScriptDraftOpener(IMcpToolCaller tools, IDocumentManager documentManager)
    {
        this.tools = tools;
        this.documentManager = documentManager;
    }

    public bool CanOpen(SniffScriptDraft draft) => draft.Tool.EndsWith(Update) && Events(ToJson(draft)) != null && tools.Has(OtherTool(draft, "_open"));

    public async Task Open(SniffScriptDraft draft)
    {
        var arguments = ToJson(draft);
        var script = new JsonObject(arguments.Where(a => a.Key != "script").Select(a => new KeyValuePair<string, JsonNode?>(a.Key, a.Value?.DeepClone())));

        await tools.Call(OtherTool(draft, "_open"), script);
        // the document becomes active, its script comes later
        for (var start = Environment.TickCount64; documentManager.ActiveDocument is not ISolutionItemDocument { IsLoading: false };)
        {
            if (Environment.TickCount64 - start > LoadingPatience.TotalMilliseconds)
                throw new McpToolException("The script takes too long to load, try again when it is there.");
            await Task.Delay(50);
        }

        var current = JsonNode.Parse(await tools.Call(OtherTool(draft, "_get"), script))!.AsObject();
        AddTo(Events(current), arguments);
        await tools.Call(draft.Tool, arguments);
    }

    /// <summary>The draft goes after the events which are there: an update replaces the whole script.</summary>
    public static void AddTo(JsonArray? existing, JsonObject draft)
    {
        var events = Events(draft)!;
        for (int i = 0; i < (existing?.Count ?? 0); ++i)
            events.Insert(i, existing![i]?.DeepClone());
    }

    private static JsonArray? Events(JsonObject json) => (json["script"]?["events"] ?? json["events"]) as JsonArray;

    private static JsonObject ToJson(SniffScriptDraft draft) => JsonSerializer.SerializeToNode(draft.Arguments, draft.Arguments.GetType())!.AsObject();

    private static string OtherTool(SniffScriptDraft draft, string suffix) => draft.Tool[..^Update.Length] + suffix;
}
