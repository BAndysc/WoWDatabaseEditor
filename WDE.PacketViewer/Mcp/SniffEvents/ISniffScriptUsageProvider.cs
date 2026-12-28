using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using WDE.Common.Database;
using WDE.Module.Attributes;
using WDE.PacketViewer.Extraction.Drafts.Models;
using WDE.PacketViewer.Extraction.Verification;
using WDE.Common.Utils;

namespace WDE.PacketViewer.Mcp.SniffEvents;

/// <summary>A dbscript, or the EventAI script of a creature when there is no table.</summary>
public readonly record struct SniffScriptUse(DbScriptTable? Table, long Id)
{
    /// <summary>e.g. "dbscripts_on_relay 123"</summary>
    public override string ToString() => $"{Table?.TableName() ?? "EventAI"} {Id}";
}

public sealed class SniffTextUsage
{
    public required string Text { get; init; }
    /// <summary>broadcast_text has the text.</summary>
    public required uint BroadcastTextId { get; init; }
    /// <summary>The scripts which say it.</summary>
    public required List<SniffScriptUse> Scripts { get; init; }
}

/// <summary>The texts which the database has, with the scripts which say them.</summary>
public sealed class TextUsages : IReadOnlyCollection<SniffTextUsage>
{
    private readonly Dictionary<string, SniffTextUsage> usages = new();

    public int Count => usages.Count;
    public IEnumerator<SniffTextUsage> GetEnumerator() => usages.Values.GetEnumerator();
    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

    /// <returns>null = the database does not have the text</returns>
    public SniffTextUsage? Of(string text) => usages.GetValueOrDefault(text);

    /// <summary>The same text can have several ids, the first one stays.</summary>
    public void Add(string text, uint broadcastText) => usages.TryAdd(text, new SniffTextUsage { Text = text, BroadcastTextId = broadcastText, Scripts = [] });
}

/// <summary>The scripts which make creatures act, by the entry.</summary>
public sealed class CreatureScriptUses
{
    public static readonly CreatureScriptUses None = new();

    private readonly Dictionary<uint, List<SniffScriptUse>> scripts = new();

    public IReadOnlyList<SniffScriptUse> Of(uint entry) => scripts.GetValueOrDefault(entry) ?? (IReadOnlyList<SniffScriptUse>)[];

    /// <param name="entry">of the creature</param>
    /// <param name="script">which makes it act</param>
    /// <param name="max">more scripts than that are not kept</param>
    public void Add(uint entry, SniffScriptUse script, int max)
    {
        if (!scripts.TryGetValue(entry, out var ofEntry))
            scripts[entry] = ofEntry = [];
        if (ofEntry.Count < max)
            ofEntry.Add(script);
    }
}

/// <summary>For cores where a creature can act without a script of its own (AIName, ScriptName) and which have no creature_text:
/// scripts of waypoints, quests, spells, events...</summary>
[NonUniqueProvider]
public interface ISniffScriptUsageProvider
{
    Task<TextUsages> FindTexts(IReadOnlyCollection<string> texts);

    /// <summary>The scripts which make creatures of the entries act.</summary>
    Task<CreatureScriptUses> FindScripts(IReadOnlyCollection<uint> entries);
}

[AutoRegister]
[SingleInstance]
[RequiresCore("CMaNGOS-WoTLK", "CMaNGOS-TBC", "CMaNGOS-Classic")]
public class MangosSniffScriptUsageProvider : ISniffScriptUsageProvider
{
    private const int MaxScripts = 5;
    /// <summary>What buddy_entry is by data_flags, when it is no creature.</summary>
    [Flags]
    private enum BuddyFlags
    {
        SpawnGroup = 0x100,
        GameObject = 0x400,
        StringId = 0x800
    }

    private const int BuddyIsNoCreature = (int)(BuddyFlags.SpawnGroup | BuddyFlags.GameObject | BuddyFlags.StringId);
    private static readonly DbScriptTable[] ScriptTables = Enum.GetValues<DbScriptTable>();

    private readonly IMySqlExecutor executor;

    public MangosSniffScriptUsageProvider(IMySqlExecutor executor)
    {
        this.executor = executor;
    }

    public async Task<CreatureScriptUses> FindScripts(IReadOnlyCollection<uint> entries)
    {
        var result = new CreatureScriptUses();
        if (entries.Count == 0)
            return result;
        var list = string.Join(", ", entries);
        var rows = await executor.ExecuteSelectSql(
            $"SELECT {(int)DbScriptTable.CreatureMovement}, `Entry`, `ScriptId` FROM `creature_movement_template` WHERE `ScriptId` <> 0 AND `Entry` IN ({list}) UNION " +
            $"SELECT {(int)DbScriptTable.CreatureMovement}, `c`.`id`, `m`.`ScriptId` FROM `creature` AS `c` JOIN `creature_movement` AS `m` ON `m`.`Id` = `c`.`guid` " +
            $"WHERE `m`.`ScriptId` <> 0 AND `c`.`id` IN ({list}) UNION " +
            // the creature which gives or ends the quest is the source of the script
            $"SELECT {(int)DbScriptTable.QuestStart}, `r`.`id`, `q`.`StartScript` FROM `creature_questrelation` AS `r` JOIN `quest_template` AS `q` ON `q`.`entry` = `r`.`quest` " +
            $"WHERE `q`.`StartScript` <> 0 AND `r`.`id` IN ({list}) UNION " +
            $"SELECT {(int)DbScriptTable.QuestEnd}, `r`.`id`, `q`.`CompleteScript` FROM `creature_involvedrelation` AS `r` JOIN `quest_template` AS `q` ON `q`.`entry` = `r`.`quest` " +
            $"WHERE `q`.`CompleteScript` <> 0 AND `r`.`id` IN ({list}) UNION " +
            string.Join(" UNION ", ScriptTables.Select(table =>
                $"SELECT {(int)table}, `buddy_entry`, `id` FROM `{table.TableName()}` WHERE `buddy_entry` IN ({list}) AND (`data_flags` & {BuddyIsNoCreature}) = 0")));
        foreach (var row in rows)
            result.Add(Convert.ToUInt32(rows.Value(row, 1)), new SniffScriptUse((DbScriptTable)Convert.ToInt32(rows.Value(row, 0)), Convert.ToInt64(rows.Value(row, 2))), MaxScripts);
        return result;
    }

    public Task<TextUsages> FindTexts(IReadOnlyCollection<string> texts) => new MangosTextFinder(executor, ScriptTables, MaxScripts).Find(texts);
}
