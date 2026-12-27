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

    public async Task<TextUsages> FindTexts(IReadOnlyCollection<string> texts)
    {
        var result = new TextUsages();
        if (texts.Count == 0)
            return result;

        var wanted = texts.ToHashSet();
        var list = string.Join(", ", texts.Select(t => t.ToSqlEscapeString()));
        var broadcast = await executor.ExecuteSelectSql($"SELECT `Id`, `Text`, `Text1` FROM `broadcast_text` WHERE `Text` IN ({list}) OR `Text1` IN ({list}) ORDER BY `Id`");
        // the same text can have several ids, any of them can be the one which is used
        var textOf = new Dictionary<long, string>();
        foreach (var row in broadcast)
        {
            var id = Convert.ToInt64(broadcast.Value(row, 0));
            foreach (var text in new[] { broadcast.Value(row, 1) as string, broadcast.Value(row, 2) as string })
            {
                if (string.IsNullOrEmpty(text) || !wanted.Contains(text))
                    continue;
                textOf[id] = text;
                result.Add(text, (uint)id);
            }
        }
        if (textOf.Count == 0)
            return result;

        var ids = string.Join(", ", textOf.Keys);
        var templates = await executor.ExecuteSelectSql($"SELECT `id`, `target_id` FROM `dbscript_random_templates` WHERE `type` = {(int)RandomTemplate.Text} AND `target_id` IN ({ids})");
        var templateTexts = new Dictionary<long, List<long>>();
        foreach (var row in templates)
        {
            var template = Convert.ToInt64(templates.Value(row, 0));
            if (!templateTexts.TryGetValue(template, out var list2))
                list2 = templateTexts[template] = new();
            list2.Add(Convert.ToInt64(templates.Value(row, 1)));
        }

        // a talk command says one of its texts, or a text of its random template
        var usesTemplate = templateTexts.Count > 0 ? $" OR `datalong` IN ({string.Join(", ", templateTexts.Keys)})" : "";
        var scripts = await executor.ExecuteSelectSql(string.Join(" UNION ALL ", ScriptTables.Select(table =>
            $"SELECT {(int)table}, `id`, `datalong`, `dataint`, `dataint2`, `dataint3`, `dataint4` FROM `{table.TableName()}` WHERE `command` = {(int)DbScriptCommand.Talk} AND " +
            $"(`dataint` IN ({ids}) OR `dataint2` IN ({ids}) OR `dataint3` IN ({ids}) OR `dataint4` IN ({ids}){usesTemplate})")));
        foreach (var row in scripts)
        {
            var script = new SniffScriptUse((DbScriptTable)Convert.ToInt32(scripts.Value(row, 0)), Convert.ToInt64(scripts.Value(row, 1)));
            if (templateTexts.TryGetValue(Convert.ToInt64(scripts.Value(row, 2)), out var random))
                foreach (var id in random)
                    Add(id, script);
            for (int i = 3; i < 7; ++i)
                Add(Convert.ToInt64(scripts.Value(row, i)), script);
        }

        var ai = await executor.ExecuteSelectSql(string.Join(" UNION ALL ", Enumerable.Range(1, EventAiEvent.MaxActions).Select(i =>
            $"SELECT `creature_id`, `action{i}_param1`, `action{i}_param2`, `action{i}_param3` FROM `creature_ai_scripts` WHERE `action{i}_type` = {(int)EventAiActionType.Text} AND " +
            $"(`action{i}_param1` IN ({ids}) OR `action{i}_param2` IN ({ids}) OR `action{i}_param3` IN ({ids}))")));
        foreach (var row in ai)
            for (int i = 1; i < 4; ++i)
                Add(Convert.ToInt64(ai.Value(row, i)), new SniffScriptUse(null, Convert.ToInt64(ai.Value(row, 0))));

        // the other text action has a text or a template of them
        var inTemplate = templateTexts.Count > 0 ? $" OR `action{{0}}_param3` IN ({string.Join(", ", templateTexts.Keys)})" : "";
        var aiTemplates = await executor.ExecuteSelectSql(string.Join(" UNION ALL ", Enumerable.Range(1, EventAiEvent.MaxActions).Select(i =>
            $"SELECT `creature_id`, `action{i}_param1`, `action{i}_param3` FROM `creature_ai_scripts` WHERE `action{i}_type` = {(int)EventAiActionType.TextOfTemplate} AND " +
            $"(`action{i}_param1` IN ({ids}){string.Format(inTemplate, i)})")));
        foreach (var row in aiTemplates)
        {
            var script = new SniffScriptUse(null, Convert.ToInt64(aiTemplates.Value(row, 0)));
            if (templateTexts.TryGetValue(Convert.ToInt64(aiTemplates.Value(row, 2)), out var random))
                foreach (var id in random)
                    Add(id, script);
            else
                Add(Convert.ToInt64(aiTemplates.Value(row, 1)), script);
        }
        return result;

        void Add(long id, SniffScriptUse script)
        {
            if (textOf.TryGetValue(id, out var text) && result.Of(text)!.Scripts is var found && found.Count < MaxScripts && !found.Contains(script))
                found.Add(script);
        }
    }
}
