using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using WDE.Common.Services.Mcp;
using WDE.Module.Attributes;
using WDE.PacketViewer.Extraction.Drafts.Models;

namespace WDE.PacketViewer.Extraction.Drafts;

/// <summary>Gives drafts to the tools of the script editors, without a change of what is open or saved.</summary>
[AutoRegister]
[SingleInstance]
public class ScriptToolClient(IMcpToolCaller tools)
{
    private const string OnlySql = "onlySql";

    private readonly record struct ChangeAnswer(string? Sql);

    /// <summary>All of the drafts can be made into SQL.</summary>
    public bool CanMakeSql(IReadOnlyList<SniffScriptDraft> drafts) => drafts.Count > 0 && drafts.All(draft => tools.Has(draft.Tool));

    /// <exception cref="McpToolException">a tool did not take its draft</exception>
    public async Task<string> SqlOf(IReadOnlyList<SniffScriptDraft> drafts)
    {
        var sql = new StringBuilder();
        foreach (var draft in drafts)
        {
            var arguments = draft.ToJson();
            arguments[OnlySql] = true;
            sql.AppendLine(DraftJson.Read<ChangeAnswer>(await tools.Call(draft.Tool, arguments)).Sql?.Trim());
        }
        return sql.ToString();
    }

    /// <summary>The scripts which the drafts replace, as they are now: to tell later if somebody changed them.</summary>
    public async Task<string> ScriptsOf(IReadOnlyList<SniffScriptDraft> drafts)
    {
        var scripts = new StringBuilder();
        foreach (var draft in drafts.Where(d => ScriptTools.IsUpdate(d.Tool)))
            scripts.AppendLine(await TextOf(draft));
        return scripts.ToString();
    }

    private async Task<string?> TextOf(SniffScriptDraft draft)
    {
        try
        {
            return (await LinesOf(draft.Tool, WithoutScript(draft.ToJson())))?.ToJsonString();
        }
        catch (McpToolException) // some of the tools refuse to read a script which does not exist
        {
            return null;
        }
    }

    /// <param name="updateTool">which writes the script</param>
    /// <param name="script">which one it is</param>
    /// <returns>false = it does not exist, or it is empty</returns>
    public async Task<bool> HasScript(string updateTool, JsonObject script)
    {
        try
        {
            return await LinesOf(updateTool, script) is { Count: > 0 };
        }
        catch (McpToolException) // some of the tools refuse to read a script which does not exist
        {
            return false;
        }
    }

    /// <param name="updateTool">which writes the script</param>
    /// <param name="script">which one it is</param>
    /// <returns>its events or rows, null = there is no script</returns>
    public async Task<JsonArray?> LinesOf(string updateTool, JsonObject script) => LinesOf(JsonNode.Parse(await tools.Call(ScriptTools.GetOf(updateTool), script))!.AsObject());

    /// <summary>The events of the AI scripts, the rows of the dbscripts.</summary>
    public static JsonArray? LinesOf(JsonObject json) => (json[ScriptJson.Script]?[ScriptJson.Events] ?? json[ScriptJson.Events] ?? json[ScriptJson.Rows]) as JsonArray;

    /// <summary>Only what tells which script it is.</summary>
    public static JsonObject WithoutScript(JsonObject arguments) =>
        new(arguments.Where(a => a.Key is not (ScriptJson.Script or ScriptJson.Rows)).Select(a => new KeyValuePair<string, JsonNode?>(a.Key, a.Value?.DeepClone())));
}
