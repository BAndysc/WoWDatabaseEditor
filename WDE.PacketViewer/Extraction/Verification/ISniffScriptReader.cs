using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using WDE.Common.Services.Mcp;
using WDE.Module.Attributes;
using WDE.PacketViewer.Extraction.Drafts.Models;

namespace WDE.PacketViewer.Extraction.Verification;

/// <summary>Reads the scripts of the core in a form which can be compared with sniffs.</summary>
[NonUniqueProvider]
public interface ISniffScriptReader
{
    /// <param name="entryOrGuid">a negative one is the guid of a spawn</param>
    /// <param name="entry">of the creature</param>
    /// <param name="drafts">they come before what is in the editor and the database</param>
    Task<ScriptedCreature> ReadCreature(long entryOrGuid, uint entry, ScriptDrafts drafts);
}

/// <param name="Tool">an update tool</param>
/// <param name="Arguments">for the tool</param>
public readonly record struct ToolCall(string Tool, JsonElement Arguments);

/// <summary>Drafts as they come from the MCP client: the arguments of the update tools.</summary>
public sealed class ScriptDrafts
{
    public static readonly ScriptDrafts None = new([]);

    private readonly IReadOnlyList<ToolCall> drafts;

    public ScriptDrafts(IReadOnlyList<ToolCall> drafts)
    {
        this.drafts = drafts;
    }

    public IReadOnlyList<ToolCall> All => drafts;

    /// <summary>There are no other scripts than the drafts: the ones of the editor and the database are not read.</summary>
    public bool AreAlone { get; private init; }

    public static ScriptDrafts Of(IEnumerable<SniffScriptDraft> drafts, bool areAlone = false) =>
        new([.. drafts.Select(d => new ToolCall(d.Tool, JsonSerializer.SerializeToElement(d.ToJson())))]) { AreAlone = areAlone };

    /// <summary>The arguments for the tool, read as its type.</summary>
    /// <exception cref="McpToolException">they have another shape</exception>
    public IEnumerable<T> Of<T>(string tool) => drafts.Where(d => d.Tool == tool).Select(d => Read<T>(d.Arguments, tool));

    /// <summary>The rows which the drafts add to the table.</summary>
    /// <exception cref="McpToolException">they have another shape</exception>
    public IEnumerable<TRow> RowsOf<TRow>(string table) => drafts.Where(d => d.Tool == ScriptTools.TableChange && Read<TableName>(d.Arguments, d.Tool).Table == table)
        .SelectMany(d => Read<TableInsertDraft<TRow>>(d.Arguments, d.Tool).Rows ?? []);

    /// <summary>The changes of single rows of the table.</summary>
    /// <exception cref="McpToolException">they have another shape</exception>
    public IEnumerable<TableUpdateDraft<long>> UpdatesOf(string table) => drafts.Where(d => d.Tool == ScriptTools.TableChange && Read<TableName>(d.Arguments, d.Tool).Table == table)
        .Select(d => Read<TableUpdateDraft<long>>(d.Arguments, d.Tool)).Where(d => d is { Key: not null, Fields: not null });

    private readonly record struct TableName(string? Table);

    private static T Read<T>(JsonElement arguments, string tool)
    {
        try
        {
            return DraftJson.Read<T>(arguments);
        }
        catch (JsonException e)
        {
            throw new McpToolException($"The draft for {tool} can't be read: {e.Message}");
        }
    }
}

/// <summary>The answers of the tools which return scripts.</summary>
public static class ScriptToolCalls
{
    /// <summary>A script which is none of the drafts.</summary>
    /// <returns>default = there is no such script, or only the drafts count</returns>
    public static async Task<T?> TryReadExisting<T>(this IMcpToolCaller tools, ScriptDrafts drafts, string tool, object arguments) where T : class =>
        drafts.AreAlone ? null : await tools.TryRead<T>(tool, arguments);

    /// <returns>default = there is no such script, or no such tool on this core</returns>
    public static async Task<T?> TryRead<T>(this IMcpToolCaller tools, string tool, object arguments) where T : class
    {
        if (!tools.Has(tool))
            return null;
        try
        {
            return DraftJson.Read<T>(await tools.Call(tool, arguments));
        }
        catch (McpNotFoundException) // it does not exist
        {
            return null;
        }
    }
}
