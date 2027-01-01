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

    /// <param name="Position">where something is summoned</param>
    /// <param name="By">what does it</param>
    private readonly record struct Place(Vector3 Position, string By);

    private readonly HashSet<(bool IsGameObject, uint Entry)> summoned = [];
    private readonly Dictionary<(bool IsGameObject, uint Entry), List<Place>> places = [];

    public void Add(bool isGameObject, uint entry) => summoned.Add((isGameObject, entry));

    public void Add(bool isGameObject, uint entry, Vector3 position, string by)
    {
        Add(isGameObject, entry);
        if (!places.TryGetValue((isGameObject, entry), out var ofEntry))
            places[(isGameObject, entry)] = ofEntry = [];
        ofEntry.Add(new Place(position, by));
    }

    public bool Contains(bool isGameObject, uint entry) => summoned.Contains((isGameObject, entry));

    /// <summary>In yards: the script says exactly where. Who walks can have left the place already.</summary>
    private const float SamePlace = 2, WalkedAway = 10;

    /// <param name="isGameObject">or a creature</param>
    /// <param name="entry">of what was seen</param>
    /// <param name="position">where it was seen first</param>
    /// <param name="walks">it was seen walking</param>
    /// <returns>what summons the entry there, null = nothing which tells the place</returns>
    public string? FindAt(bool isGameObject, uint entry, Vector3 position, bool walks) =>
        places.GetValueOrDefault((isGameObject, entry))?.Find(place => Vector3.Distance(place.Position, position) <= (walks ? WalkedAway : SamePlace)).By;

    private const int ColumnOfPosition = 1, ColumnOfSource = 4;

    /// <param name="isGameObject">or creatures</param>
    /// <param name="executor">of the world database</param>
    /// <param name="query">its first column is the entry, and when the place is known x, y, z and what summons it there follow</param>
    internal async Task Load(bool isGameObject, IMySqlExecutor executor, string query)
    {
        var rows = await executor.ExecuteSelectSql(query);
        foreach (var row in rows)
        {
            var entry = Convert.ToUInt32(rows.Value(row, 0));
            if (rows.Columns > ColumnOfSource)
                Add(isGameObject, entry, new Vector3(Coordinate(row, 0), Coordinate(row, 1), Coordinate(row, 2)), Convert.ToString(rows.Value(row, ColumnOfSource)) ?? "");
            else
                Add(isGameObject, entry);
        }

        float Coordinate(int row, int axis) => Convert.ToSingle(rows.Value(row, ColumnOfPosition + axis));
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
    private const int TargetPosition = 8;

    public async Task<ScriptedSummons> Load()
    {
        var summons = new ScriptedSummons();
        await LoadScripts(summons, false, SmartActionType.Summon);
        await LoadScripts(summons, true, SmartActionType.SummonObject);
        await summons.Load(false, executor, "SELECT `entry`, `position_x`, `position_y`, `position_z`, CONCAT('The summon group ', `groupId`, ' of ', `summonerId`) FROM `creature_summon_groups`");
        return summons;
    }

    private async Task LoadScripts(ScriptedSummons summons, bool isGameObject, SmartActionType action)
    {
        await summons.Load(isGameObject, executor, $"SELECT DISTINCT `action_param1` FROM `smart_scripts` WHERE `action_type` = {(int)action} AND `target_type` <> {TargetPosition}");
        await summons.Load(isGameObject, executor, $"SELECT `action_param1`, `target_x`, `target_y`, `target_z`, CONCAT('The script of ', `entryorguid`) FROM `smart_scripts` WHERE `action_type` = {(int)action} AND `target_type` = {TargetPosition}");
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
        await summons.Load(false, executor, string.Join(" UNION ", Enumerable.Range(1, EventAiActions).Select(i => $"SELECT `action{i}_param1` FROM `creature_ai_scripts` WHERE `action{i}_type` IN ({(int)EventAiActionType.Summon}, {(int)EventAiActionType.SummonAtPlace}) AND `action{i}_param1` > 0")));
        await summons.Load(false, executor, string.Join(" UNION ALL ", Enum.GetValues<DbScriptTable>().Select(table =>
            $"SELECT `datalong`, `x`, `y`, `z`, CONCAT('{table.TableName()} ', `id`) FROM `{table.TableName()}` WHERE `command` = {(int)DbScriptCommand.Summon}")));
        return summons;
    }
}
