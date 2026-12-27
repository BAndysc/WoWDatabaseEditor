using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using WDE.Common.Database;
using WDE.Common.Services.Mcp;
using WDE.Module.Attributes;
using WDE.PacketViewer.Extraction.Drafts;
using WDE.PacketViewer.Extraction.Drafts.Models;

namespace WDE.PacketViewer.Extraction.Verification;

/// <summary>Puts scripts together for the update tool of the core. The events are not read into the typed models: they
/// can have things which the models don't know, and nothing of the script of the user can be lost.</summary>
[NonUniqueProvider]
public interface ISniffScriptComposer
{
    /// <summary>One draft per script instead of several which would replace each other.</summary>
    IReadOnlyList<SniffScriptDraft> Join(IReadOnlyList<SniffScriptDraft> drafts);

    /// <summary>The script of the creature with the planned events of the draft. Other drafts (texts) are kept.</summary>
    Task<IReadOnlyList<SniffScriptDraft>> Merge(long entryOrGuid, IReadOnlyList<SniffScriptDraft> joined, MergePlan plan);
}

public abstract class ScriptComposerBase(IMcpToolCaller tools) : ISniffScriptComposer
{
    private const string EntryOrGuid = "entryOrGuid", Script = "script", Events = "events", Conditions = "conditions", ScriptType = "scriptType";
    /// <summary>Only for the reader, the update tools don't take them.</summary>
    private static readonly string[] OnlyForReading = ["readable", "line"];

    protected abstract string UpdateTool { get; }
    protected abstract string GetTool { get; }
    protected abstract object ReferenceOf(long entryOrGuid);
    /// <summary>In the answer of the get tool.</summary>
    protected abstract JsonArray? EventsOf(JsonObject answer);

    public IReadOnlyList<SniffScriptDraft> Join(IReadOnlyList<SniffScriptDraft> drafts)
    {
        var result = new List<SniffScriptDraft>();
        var scripts = new Dictionary<string, JsonArray>();
        foreach (var draft in drafts)
        {
            if (draft.Tool != UpdateTool)
            {
                result.Add(draft);
                continue;
            }
            var arguments = draft.ToJson();
            var events = arguments[Script]![Events]!.AsArray();
            var key = $"{arguments[EntryOrGuid]} {arguments[ScriptType]}";
            if (scripts.TryGetValue(key, out var first))
            {
                foreach (var e in events)
                    first.Add(e!.DeepClone());
                continue;
            }
            scripts[key] = events;
            result.Add(new SniffScriptDraft { Tool = UpdateTool, Arguments = arguments });
        }
        return result;
    }

    public async Task<IReadOnlyList<SniffScriptDraft>> Merge(long entryOrGuid, IReadOnlyList<SniffScriptDraft> joined, MergePlan plan)
    {
        var index = joined.ToList().FindIndex(d => d.Tool == UpdateTool && (long)d.ToJson()[EntryOrGuid]! == entryOrGuid);
        if (index == -1)
            return joined;
        var arguments = joined[index].ToJson();
        var drafted = arguments[Script]![Events]!.AsArray();
        var events = EventsOf(JsonNode.Parse(await tools.Call(GetTool, ReferenceOf(entryOrGuid)))!.AsObject())?.DeepClone().AsArray() ?? [];
        foreach (var e in events)
            RemoveReadable(e);
        foreach (var taken in plan.Taken)
        {
            var e = drafted[taken.Draft]!.DeepClone();
            if (taken.InsteadOf is { } old)
            {
                if (events[old]![Conditions] is { } conditions)
                    e[Conditions] = conditions.DeepClone();
                events[old] = e;
            }
            else
                events.Add(e);
        }
        arguments[Script]![Events] = events;
        return [.. joined.Select((draft, i) => i == index ? new SniffScriptDraft { Tool = UpdateTool, Arguments = arguments } : draft)];
    }

    private static void RemoveReadable(JsonNode? node)
    {
        switch (node)
        {
            case JsonObject o:
                foreach (var name in OnlyForReading)
                    o.Remove(name);
                foreach (var (_, child) in o)
                    RemoveReadable(child);
                break;
            case JsonArray array:
                foreach (var child in array)
                    RemoveReadable(child);
                break;
        }
    }
}

[AutoRegister]
[SingleInstance]
[RequiresCore("CMaNGOS-WoTLK", "CMaNGOS-TBC", "CMaNGOS-Classic")]
public class EventAiComposer(IMcpToolCaller tools) : ScriptComposerBase(tools)
{
    protected override string UpdateTool => ScriptTools.EventAiUpdate;
    protected override string GetTool => ScriptTools.EventAiGet;
    protected override object ReferenceOf(long entryOrGuid) => new EventAiReference(entryOrGuid);
    protected override JsonArray? EventsOf(JsonObject answer) => answer["script"]?["events"]?.AsArray();
}

[AutoRegister]
[SingleInstance]
[RequiresCore("TrinityWrath", "TrinityMaster", "TrinityCata", "Azeroth")]
public class SmartScriptComposer(IMcpToolCaller tools) : ScriptComposerBase(tools)
{
    protected override string UpdateTool => ScriptTools.SmartScriptUpdate;
    protected override string GetTool => ScriptTools.SmartScriptGet;
    protected override object ReferenceOf(long entryOrGuid) => new SmartScriptReference(entryOrGuid, SmartScriptType.Creature);
    protected override JsonArray? EventsOf(JsonObject answer) => answer["events"]?.AsArray();
}
