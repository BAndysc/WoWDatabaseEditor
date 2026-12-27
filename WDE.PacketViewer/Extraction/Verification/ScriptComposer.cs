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

    /// <summary>The update tools replace whole scripts: the events which the creatures have already come before the ones of the drafts.</summary>
    /// <returns>the drafts, and the creatures which had events</returns>
    Task<(IReadOnlyList<SniffScriptDraft> Drafts, IReadOnlyList<KeptEvents> Kept)> KeepExisting(IReadOnlyList<SniffScriptDraft> drafts);

    /// <summary>The script of the creature with the planned events of the draft. Other drafts (texts) are kept.</summary>
    Task<IReadOnlyList<SniffScriptDraft>> Merge(long entryOrGuid, IReadOnlyList<SniffScriptDraft> joined, MergePlan plan);
}

/// <summary>So many events of the script of a creature were put before a draft.</summary>
public readonly record struct KeptEvents(long EntryOrGuid, int Count);

public abstract class ScriptComposerBase(IMcpToolCaller tools) : ISniffScriptComposer
{
    private const string EntryOrGuid = "entryOrGuid", Script = "script", Events = "events", Conditions = "conditions", ScriptType = "scriptType", Actions = "actions", Target = "target", Id = "id";
    /// <summary>Only for the reader, the update tools don't take them.</summary>
    private static readonly string[] OnlyForReading = ["readable", "line"];

    protected abstract string UpdateTool { get; }
    protected abstract string GetTool { get; }
    protected abstract object ReferenceOf(long entryOrGuid);
    /// <summary>The action of the core which says something.</summary>
    protected abstract int SpeakAction { get; }
    /// <summary>Not e.g. a timed list.</summary>
    protected virtual bool IsOfCreature(JsonObject arguments) => true;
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

    public async Task<(IReadOnlyList<SniffScriptDraft> Drafts, IReadOnlyList<KeptEvents> Kept)> KeepExisting(IReadOnlyList<SniffScriptDraft> drafts)
    {
        var result = new List<SniffScriptDraft>();
        var kept = new List<KeptEvents>();
        foreach (var draft in drafts)
        {
            var arguments = draft.ToJson();
            // the ids of timed lists are new ones
            if (draft.Tool != UpdateTool || !IsOfCreature(arguments))
            {
                result.Add(draft);
                continue;
            }
            var entryOrGuid = (long)arguments[EntryOrGuid]!;
            var events = await ReadEvents(entryOrGuid);
            if (events.Count > 0)
                kept.Add(new KeptEvents(entryOrGuid, events.Count));
            foreach (var e in arguments[Script]![Events]!.AsArray())
                events.Add(e!.DeepClone());
            arguments[Script]![Events] = events;
            result.Add(new SniffScriptDraft { Tool = UpdateTool, Arguments = arguments });
        }
        return (result, kept);
    }

    private async Task<JsonArray> ReadEvents(long entryOrGuid)
    {
        JsonArray? events;
        try
        {
            events = EventsOf(JsonNode.Parse(await tools.Call(GetTool, ReferenceOf(entryOrGuid)))!.AsObject())?.DeepClone().AsArray();
        }
        catch (McpNotFoundException) // it has no script
        {
            return [];
        }
        foreach (var e in events ?? [])
            RemoveReadable(e);
        return events ?? [];
    }

    public async Task<IReadOnlyList<SniffScriptDraft>> Merge(long entryOrGuid, IReadOnlyList<SniffScriptDraft> joined, MergePlan plan)
    {
        var index = joined.ToList().FindIndex(d => d.Tool == UpdateTool && (long)d.ToJson()[EntryOrGuid]! == entryOrGuid);
        if (index == -1)
            return joined;
        var arguments = joined[index].ToJson();
        var drafted = arguments[Script]![Events]!.AsArray();
        var events = await ReadEvents(entryOrGuid);
        // (first, the added events come after the ones which are there)
        foreach (var lines in plan.Lines)
            foreach (var action in drafted[lines.Draft]![Actions]!.AsArray().Where(a => (int)a![Id]! == SpeakAction))
                events[lines.Event]![Actions]!.AsArray().Add(action!.DeepClone());
        foreach (var taken in plan.Taken)
        {
            var e = drafted[taken.Draft]!.DeepClone();
            if (taken.InsteadOf is { } old)
            {
                if (events[old]![Conditions] is { } conditions)
                    e[Conditions] = conditions.DeepClone();
                if (taken.KeepsTarget && events[old]![Actions] is JsonArray { Count: 1 } before && e[Actions] is JsonArray { Count: 1 } after && before[0]![Target] is { } target)
                    after[0]![Target] = target.DeepClone();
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
    protected override int SpeakAction => (int)EventAiActionType.Text;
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
    protected override int SpeakAction => (int)SmartActionType.Talk;
    protected override object ReferenceOf(long entryOrGuid) => new SmartScriptReference(entryOrGuid, SmartScriptType.Creature);
    protected override bool IsOfCreature(JsonObject arguments) => DraftJson.Read<SmartScriptReference>(arguments.ToJsonString()).ScriptType == SmartScriptType.Creature;
    protected override JsonArray? EventsOf(JsonObject answer) => answer["events"]?.AsArray();
}
