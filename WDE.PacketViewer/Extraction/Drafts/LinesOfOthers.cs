using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using WDE.Common.Database;
using WDE.Module.Attributes;
using WDE.PacketViewer.Extraction.Drafts.Models;

namespace WDE.PacketViewer.Extraction.Drafts;

/// <summary>A script of somebody else which makes a creature say something.</summary>
/// <param name="Group">of creature_text</param>
/// <param name="ScriptType">whose script it is</param>
/// <param name="ScriptId">the entry, the guid or the number of the list</param>
public readonly record struct LineOfOther(long Group, SmartScriptType ScriptType, long ScriptId)
{
    /// <summary>What the draft says already comes from there.</summary>
    /// <param name="drafted">the new events</param>
    /// <param name="others">of the creature</param>
    /// <returns>null = no</returns>
    public static string? NoteOf(IEnumerable<SmartEvent> drafted, IReadOnlyList<LineOfOther> others)
    {
        if (others.Count == 0)
            return null;
        var said = drafted.SelectMany(e => e.Actions ?? []).Where(a => a.Id == SmartActionType.Talk && a.Source.SpeakerOf(0) == 0).Select(a => a.Params[0]).ToHashSet();
        var twice = others.Where(o => said.Contains(o.Group)).ToList();
        return twice.Count == 0 ? null
            : DraftQuestion.Of($"Another script makes it say the same already: {string.Join(", ", twice.Select(o => $"{o.ScriptType} {o.ScriptId} (group {o.Group})").Distinct())}. With the draft it would say it twice: leave the line out, or remove it there");
    }
}

/// <summary>Only for the cores whose creatures say groups of texts.</summary>
[NonUniqueProvider]
public interface ILinesOfOthersProvider
{
    /// <summary>What the scripts of others make the creatures say.</summary>
    /// <param name="entries">of the creatures</param>
    /// <returns>by the entry of who speaks</returns>
    Task<ILookup<uint, LineOfOther>> Of(IReadOnlyCollection<uint> entries);
}

[AutoRegister]
[SingleInstance]
[RequiresCore("TrinityMaster", "TrinityCata", "TrinityWrath", "Azeroth")]
internal class SmartLinesOfOthersProvider(IMySqlExecutor executor) : ILinesOfOthersProvider
{
    public async Task<ILookup<uint, LineOfOther>> Of(IReadOnlyCollection<uint> entries)
    {
        if (entries.Count == 0)
            return Enumerable.Empty<LineOfOther>().ToLookup(_ => 0u);
        var speakers = string.Join(", ", entries);
        var rows = await executor.ExecuteSelectSql("SELECT DISTINCT `speaker`, `action_param1`, `source_type`, `entryorguid` FROM (" +
            $"SELECT IF(`target_type` = {(int)SmartTargetType.CreatureGuid}, `target_param2`, `target_param1`) AS `speaker`, `action_param1`, `source_type`, `entryorguid` FROM `smart_scripts` WHERE `action_type` = {(int)SmartActionType.Talk} AND (" +
            $"`target_type` IN ({(int)SmartTargetType.CreatureRange}, {(int)SmartTargetType.CreatureDistance}, {(int)SmartTargetType.ClosestCreature}) AND `target_param1` IN ({speakers}) OR " +
            $"`target_type` = {(int)SmartTargetType.CreatureGuid} AND `target_param2` IN ({speakers}))) AS `lines` WHERE NOT (`source_type` = {(int)SmartScriptType.Creature} AND `entryorguid` = `speaker`)");
        return rows.ToLookup(row => Convert.ToUInt32(rows.Value(row, 0)),
            row => new LineOfOther(Convert.ToInt64(rows.Value(row, 1)), (SmartScriptType)Convert.ToInt32(rows.Value(row, 2)), Convert.ToInt64(rows.Value(row, 3))));
    }
}
