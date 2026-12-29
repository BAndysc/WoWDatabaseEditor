using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using WDE.Common.Database;
using WDE.Module.Attributes;
using WDE.PacketViewer.Extraction.Drafts.Models;

namespace WDE.PacketViewer.Extraction;

/// <summary>The creatures and gameobjects which scripts of the database summon.</summary>
public sealed class ScriptedSummons
{
    public static readonly ScriptedSummons None = new();

    private readonly HashSet<(bool IsGameObject, uint Entry)> summoned = [];

    public void Add(bool isGameObject, uint entry) => summoned.Add((isGameObject, entry));

    public bool Contains(bool isGameObject, uint entry) => summoned.Contains((isGameObject, entry));

    /// <param name="isGameObject">or creatures</param>
    /// <param name="executor">of the world database</param>
    /// <param name="query">its first column is the entry</param>
    internal async Task Load(bool isGameObject, IMySqlExecutor executor, string query)
    {
        var rows = await executor.ExecuteSelectSql(query);
        foreach (var row in rows)
            Add(isGameObject, Convert.ToUInt32(rows.Value(row, 0)));
    }
}

[NonUniqueProvider]
public interface IScriptedSummonsProvider
{
    Task<ScriptedSummons> Load();
}

[AutoRegister]
[SingleInstance]
[RequiresCore("TrinityMaster", "TrinityCata", "TrinityWrath", "Azeroth")]
public class SmartScriptedSummonsProvider(IMySqlExecutor executor) : IScriptedSummonsProvider
{
    public async Task<ScriptedSummons> Load()
    {
        var summons = new ScriptedSummons();
        await summons.Load(false, executor, $"SELECT `action_param1` FROM `smart_scripts` WHERE `action_type` = {(int)SmartActionType.Summon} UNION SELECT `entry` FROM `creature_summon_groups`");
        await summons.Load(true, executor, $"SELECT DISTINCT `action_param1` FROM `smart_scripts` WHERE `action_type` = {(int)SmartActionType.SummonObject}");
        return summons;
    }
}

[AutoRegister]
[SingleInstance]
[RequiresCore("CMaNGOS-WoTLK", "CMaNGOS-TBC", "CMaNGOS-Classic")]
public class MangosScriptedSummonsProvider(IMySqlExecutor executor) : IScriptedSummonsProvider
{
    /// <summary>In a row of EventAI.</summary>
    private const int EventAiActions = 3;

    public async Task<ScriptedSummons> Load()
    {
        var summons = new ScriptedSummons();
        await summons.Load(false, executor, string.Join(" UNION ",
        [
            .. Enumerable.Range(1, EventAiActions).Select(i => $"SELECT `action{i}_param1` FROM `creature_ai_scripts` WHERE `action{i}_type` IN ({(int)EventAiActionType.Summon}, {(int)EventAiActionType.SummonAtPlace}) AND `action{i}_param1` > 0"),
            .. Enum.GetValues<DbScriptTable>().Select(table => $"SELECT `datalong` FROM `{table.TableName()}` WHERE `command` = {(int)DbScriptCommand.Summon}")
        ]));
        return summons;
    }
}
