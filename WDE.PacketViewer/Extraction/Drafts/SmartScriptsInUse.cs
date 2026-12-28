using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using WDE.Common.Database;
using WDE.Common.Services.Mcp;
using WDE.PacketViewer.Extraction.Drafts.Models;
using WDE.PacketViewer.Extraction.Verification;

namespace WDE.PacketViewer.Extraction.Drafts;

/// <summary>What the script of a creature uses already.</summary>
/// <param name="LastSignal">the highest number of the events which start its scenes</param>
/// <param name="NextGroup">of texts, the first which its lines don't use</param>
internal readonly record struct SmartScriptUse(long LastSignal, long NextGroup);

/// <summary>Looks into the scripts which exist already, so that a draft fits to them.</summary>
internal sealed class SmartScriptsInUse(IDatabaseProvider database, IMcpToolCaller tools)
{
    /// <summary>A second scene gets its own signals and texts. The script which is open in the editor counts, saved or not.</summary>
    public async Task<SmartScriptUse> Of(uint entry)
    {
        if (!tools.Has(ScriptTools.SmartScriptGet))
            return default;
        SmartScript script;
        try
        {
            script = DraftJson.Read<SmartScript>(await tools.Call(ScriptTools.SmartScriptGet, new SmartScriptReference(entry, SmartScriptType.Creature)));
        }
        catch (McpNotFoundException) // it has no script
        {
            return default;
        }
        long signal = 0, group = 0;
        foreach (var e in script.Events)
        {
            if (e.Id == SmartEventType.DataSet && e.Params[0] == SmartDrafts.StartData)
                signal = Math.Max(signal, e.Params[1]);
            foreach (var action in e.Actions ?? [])
                if (action is { Id: SmartActionType.Talk, Source: null or { Id: SmartTargetType.None or SmartTargetType.Self } })
                    group = Math.Max(group, action.Params[0] + 1);
        }
        return new SmartScriptUse(signal, group);
    }

    public async Task AddNotes(uint entry, SmartScriptType type, List<string> notes)
    {
        var lines = await database.GetScriptForAsync(entry, (int)entry, type);
        if (lines.Count > 0)
            notes.Add($"{type} {entry} has a script of {lines.Count} lines");
        if (type != SmartScriptType.Creature)
            return;
        if (await SpawnScripts.Find(database, entry) is { Count: > 0 } spawns)
            notes.Add($"{spawns.Count} spawns of {entry} have a script of their own ({spawns.First(ShownItems.InNote, guid => $"-{guid}")}): " +
                      "they don't run the one of the entry, so look at it (smart_script_get) and add the events there when the actor is one of them");
    }
}
