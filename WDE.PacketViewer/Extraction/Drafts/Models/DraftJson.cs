using System;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace WDE.PacketViewer.Extraction.Drafts.Models;

/// <summary>The drafts are the arguments of the MCP tools of the script editors, and what these tools return is read with
/// the same types. (The enums tell on their own how they are written.)</summary>
public static class DraftJson
{
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web) { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };
    private static readonly JsonSerializerOptions Indented = new(Options) { WriteIndented = true };

    public static JsonObject ToJson(this SniffScriptDraft draft) => JsonSerializer.SerializeToNode(draft.Arguments, draft.Arguments.GetType(), Options)!.AsObject();

    /// <summary>A part of the arguments.</summary>
    public static JsonObject ToJson<T>(T part) where T : class => JsonSerializer.SerializeToNode(part, Options)!.AsObject();

    public static JsonElement ToElement<T>(T part) where T : class => JsonSerializer.SerializeToElement(part, Options);

    public static string ToReadableText(this SniffScriptDraft draft) => JsonSerializer.Serialize(draft.Arguments, draft.Arguments.GetType(), Indented);

    private static readonly JsonSerializerOptions IndexedParameters = new() { Converters = { new ScriptParametersConverter.Indexed() } };

    /// <summary>All script tools take them this way.</summary>
    public static JsonNode ToIndexedJson(this ScriptParameters parameters) => JsonSerializer.SerializeToNode(parameters, IndexedParameters)!;

    public static T Read<T>(string json) => JsonSerializer.Deserialize<T>(json, Options) ?? throw new JsonException("Nothing to read");

    public static T Read<T>(JsonElement json) => json.Deserialize<T>(Options) ?? throw new JsonException("Nothing to read");
}

public static class ScriptNames
{
    /// <returns>null = nothing here writes it, so it has no name</returns>
    public static string? Of<T>(T id) where T : struct, Enum => Enum.GetName(id);
}

/// <summary>The MCP tools of the script editors.</summary>
public static class ScriptTools
{
    public const string EventAiUpdate = "eventai_update", EventAiGet = "eventai_get";
    public const string DbScriptUpdate = "dbscript_update", DbScriptGet = "dbscript_get";
    public const string SmartScriptUpdate = "smart_script_update", SmartScriptGet = "smart_script_get";
    public const string TableChange = "table_change";
    public const string SniffSceneDraft = "sniff_scene_draft";

    private const string Update = "_update", Get = "_get", Open = "_open", Validate = "_validate";

    /// <summary>It replaces a whole script.</summary>
    public static bool IsUpdate(string tool) => tool.EndsWith(Update);
    /// <summary>The tool which reads what the update tool writes.</summary>
    public static string GetOf(string updateTool) => updateTool[..^Update.Length] + Get;
    /// <summary>The tool which checks what the update tool would write.</summary>
    public static string ValidateOf(string updateTool) => updateTool[..^Update.Length] + Validate;
    /// <summary>The tool which opens the editor of what the update tool writes.</summary>
    public static string OpenOf(string updateTool) => updateTool[..^Update.Length] + Open;
}

/// <summary>The names in the arguments and the answers of the script tools, where their JSON is changed without reading it into a type.</summary>
public static class ScriptJson
{
    public const string EntryOrGuid = "entryOrGuid", ScriptType = "scriptType", Script = "script", Events = "events", Rows = "rows";
    public const string Conditions = "conditions", Actions = "actions", Target = "target", Id = "id", Params = "params", Flags = "flags", Chance = "chance", Difficulties = "difficulties";
    /// <summary>When an event runs: of EventAI the phases in which it does not, of SmartAI the ones in which it does.</summary>
    public const string PhaseMask = "phaseMask", Phases = "phases";
}
