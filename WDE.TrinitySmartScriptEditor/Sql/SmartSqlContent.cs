using System;
using System.Collections.Generic;
using System.Linq;
using WDE.Common.CoreVersion;
using WDE.Common.Database;
using WDE.Common.Services.QueryParser.Models;
using WDE.SmartScriptEditor.Models;
using WDE.SqlInterpreter.Changes;

namespace WDE.TrinitySmartScriptEditor.Sql;

public readonly record struct SmartSqlKey(int EntryOrGuid, SmartScriptType Type)
{
    public override string ToString() => $"{Type} {EntryOrGuid}";
}

/// <summary>A text which the SQL adds.</summary>
public readonly record struct SmartSqlText(uint Entry, byte Group, int Type);

/// <summary>A path which the SQL adds.</summary>
/// <param name="Table">where its points are</param>
/// <param name="TableName">the same, as in the SQL</param>
/// <param name="Path">its id</param>
/// <param name="LastPoint">the biggest id</param>
public readonly record struct SmartSqlPath(WaypointTables Table, string TableName, uint Path, uint LastPoint);

/// <summary>What SQL statements would put into the database, as far as smart scripts need it.</summary>
public sealed class SmartSqlContent
{
    private const string ScriptsTable = "smart_scripts", TextsTable = "creature_text", ConditionsTable = "conditions", AiNameColumn = "AIName";
    private const int DefaultChance = 100;

    private const string AccessoriesTable = "vehicle_template_accessory", ClicksTable = "npc_spellclick_spells";

    private readonly record struct PointsTable(string Name, string Path, string Point, WaypointTables Family);

    /// <summary>The same family has other tables on other cores.</summary>
    private static readonly PointsTable[] PointTables =
    [
        new("waypoint_path_node", "PathId", "NodeId", WaypointTables.WaypointData),
        new("waypoint_data", "id", "point", WaypointTables.WaypointData),
        new("waypoints", "entry", "pointid", WaypointTables.SmartScriptWaypoint)
    ];

    private readonly Dictionary<SmartSqlKey, List<ISmartScriptLine>> scripts = new();
    private readonly List<SmartSqlText> texts = [];
    private readonly Dictionary<(WaypointTables, uint), SmartSqlPath> paths = new();
    private readonly SqlChanges sql;
    private readonly List<(SmartSqlKey Script, int Row)> conditions = [];
    private readonly List<IConditionLine> allConditions = [];
    private readonly HashSet<(string Table, long Entry)> aiNames = [];
    private readonly SortedSet<uint> vehiclesWithAccessories = [];
    private readonly HashSet<uint> clickable = [];
    private readonly List<string> problems = [];

    private SmartSqlContent(SqlChanges sql) => this.sql = sql;

    /// <summary>The rows which the SQL adds to scripts. A script of which it only changes or deletes some has none.</summary>
    public IReadOnlyDictionary<SmartSqlKey, List<ISmartScriptLine>> Scripts => scripts;
    public IReadOnlyList<SmartSqlText> Texts => texts;
    public IReadOnlyCollection<SmartSqlPath> Paths => paths.Values;
    /// <summary>Of scripts and of anything else.</summary>
    public IReadOnlyList<IConditionLine> Conditions => allConditions;
    /// <summary>Vehicles which get accessories, but no spell for a click: a core which finds none in its database, too, skips them.</summary>
    public IEnumerable<uint> AccessoriesWithoutClick => vehiclesWithAccessories.Where(v => !clickable.Contains(v));
    /// <summary>Values which can't be read.</summary>
    public IReadOnlyList<string> Problems => problems;

    public bool Deletes(ISmartScriptLine line) => sql.Deletes(ScriptsTable, column => ValueOf(line, column));

    /// <summary>The script after the SQL: its new rows, and the ones which stay.</summary>
    /// <param name="key">of the script</param>
    /// <param name="before">its rows in the database</param>
    public List<ISmartScriptLine> ScriptAfter(SmartSqlKey key, IReadOnlyList<ISmartScriptLine> before)
    {
        List<ISmartScriptLine> added = scripts.GetValueOrDefault(key) ?? [];
        List<ISmartScriptLine> all = [.. added, .. before.Where(k => !added.Exists(l => l.Id == k.Id) && !Deletes(k))];
        for (int i = 0; i < all.Count; ++i)
            all[i] = Updated(all[i]);
        all.Sort((a, b) => a.Id.CompareTo(b.Id));
        return all;
    }

    private ISmartScriptLine Updated(ISmartScriptLine line)
    {
        AbstractSmartScriptLine? changed = null;
        foreach (var update in sql.UpdatesOf(ScriptsTable, column => ValueOf(line, column)))
            Set(changed ??= new AbstractSmartScriptLine(line), update.ColumnName, update.Value);
        return changed ?? line;
    }

    /// <param name="key">of the script</param>
    /// <param name="row">of the script, which has the conditions</param>
    public bool DeletesConditionsOf(SmartSqlKey key, int row) => sql.Deletes(ConditionsTable, column => column switch
    {
        "sourcetypeorreferenceid" => SmartConstants.ConditionSourceSmartScript,
        "sourcegroup" => row + SmartSqlConditionChecks.GroupOffset,
        "sourceentry" => key.EntryOrGuid,
        "sourceid" => (int)key.Type,
        _ => null
    });

    /// <summary>Rows of the script for which the SQL adds conditions.</summary>
    /// <param name="key">of the script</param>
    public IEnumerable<int> RowsWithConditions(SmartSqlKey key) => conditions.Where(c => c.Script == key).Select(c => c.Row);

    /// <param name="table">of the templates</param>
    /// <param name="entry">of the template</param>
    public bool SetsAiName(string table, uint entry) => aiNames.Contains((table, entry));

    public static SmartSqlContent Read(SqlChanges sql)
    {
        var content = new SmartSqlContent(sql);
        foreach (var query in sql.Queries)
            switch (query)
            {
                case InsertQuery insert:
                    content.Read(insert);
                    break;
                case UpdateQuery update when update.Updates.Any(u => Is(u.ColumnName, AiNameColumn) && u.Value is string { Length: > 0 }):
                    foreach (var value in NumbersOf(update.Where))
                        content.aiNames.Add((update.TableName.Table.ToLowerInvariant(), value));
                    break;
                case UpdateQuery update when Is(update.TableName.Table, ScriptsTable):
                    content.AddTouched(update.Where);
                    break;
                case DeleteQuery delete when Is(delete.TableName.Table, ScriptsTable):
                    content.AddTouched(delete.Where);
                    break;
            }
        foreach (var lines in content.scripts.Values)
            lines.Sort((a, b) => a.Id.CompareTo(b.Id));
        return content;
    }

    private void AddTouched(WhereCondition where)
    {
        foreach (var condition in where.Conditions)
        {
            var row = new SqlRow(condition.Columns, condition.Values);
            if (row.Number("entryorguid") is not 0 and var entry)
                scripts.TryAdd(new SmartSqlKey((int)entry, (SmartScriptType)row.Number("source_type")), []);
        }
    }

    private static long? ValueOf(ISmartScriptLine line, string column) => column switch
    {
        "entryorguid" => line.EntryOrGuid,
        "source_type" => line.ScriptSourceType,
        "id" => line.Id,
        "link" => line.Link,
        "event_type" => line.EventType,
        "event_param1" => line.EventParam1,
        "event_phase_mask" => line.EventPhaseMask,
        "action_type" => line.ActionType,
        "action_param1" => line.ActionParam1,
        "target_type" => line.TargetType,
        _ => null
    };

    private static bool Is(string name, string other) => name.Equals(other, StringComparison.OrdinalIgnoreCase);

    private static IEnumerable<long> NumbersOf(WhereCondition where) => where.Conditions.SelectMany(c => c.Values).OfType<long>();

    private void Read(InsertQuery insert)
    {
        var table = insert.TableName.Table;
        if (Is(table, ScriptsTable))
            foreach (var row in insert.Inserts)
                AddLine(insert.Columns, row);
        else if (Is(table, TextsTable))
            foreach (var row in insert.Inserts)
                texts.Add(new SmartSqlText((uint)Number(insert.Columns, row, "CreatureID"), (byte)Number(insert.Columns, row, "GroupID"), (int)Number(insert.Columns, row, "Type")));
        else if (Is(table, AccessoriesTable))
            foreach (var row in insert.Inserts)
                vehiclesWithAccessories.Add((uint)Number(insert.Columns, row, "entry"));
        else if (Is(table, ClicksTable))
            foreach (var row in insert.Inserts)
                clickable.Add((uint)Number(insert.Columns, row, "npc_entry"));
        else if (Is(table, ConditionsTable))
        {
            foreach (var row in insert.Inserts)
            {
                var condition = ConditionOf(insert.Columns, row);
                allConditions.Add(condition);
                if (condition.SourceType == SmartConstants.ConditionSourceSmartScript)
                    conditions.Add((new SmartSqlKey(condition.SourceEntry, (SmartScriptType)condition.SourceId), (int)condition.SourceGroup - SmartSqlConditionChecks.GroupOffset));
            }
        }
        else if (Array.Find(PointTables, t => Is(table, t.Name)) is { Name: not null } points)
            foreach (var row in insert.Inserts)
            {
                var (path, point) = ((uint)Number(insert.Columns, row, points.Path), (uint)Number(insert.Columns, row, points.Point));
                var last = paths.GetValueOrDefault((points.Family, path)).LastPoint;
                paths[(points.Family, path)] = new SmartSqlPath(points.Family, points.Name, path, Math.Max(last, point));
            }
    }

    private AbstractConditionLine ConditionOf(IReadOnlyList<string> columns, IReadOnlyList<object> row)
    {
        int text = IndexOf(columns, "ConditionStringValue1");
        return new AbstractConditionLine
        {
            SourceType = (int)Number(columns, row, "SourceTypeOrReferenceId"), SourceGroup = Number(columns, row, "SourceGroup"), SourceEntry = (int)Number(columns, row, "SourceEntry"),
            SourceId = (int)Number(columns, row, "SourceId"), ElseGroup = (int)Number(columns, row, "ElseGroup"), ConditionType = (int)Number(columns, row, "ConditionTypeOrReference"),
            ConditionTarget = (byte)Number(columns, row, "ConditionTarget"), ConditionValue1 = Number(columns, row, "ConditionValue1"), ConditionValue2 = Number(columns, row, "ConditionValue2"),
            ConditionValue3 = Number(columns, row, "ConditionValue3"), ConditionStringValue1 = text < 0 ? "" : row[text] as string ?? "", NegativeCondition = (int)Number(columns, row, "NegativeCondition")
        };
    }

    private long Number(IReadOnlyList<string> columns, IReadOnlyList<object> row, string column)
    {
        int index = IndexOf(columns, column);
        return index < 0 ? 0 : Number(column, row[index]);
    }

    private static int IndexOf(IReadOnlyList<string> columns, string column)
    {
        for (int i = 0; i < columns.Count; ++i)
            if (Is(columns[i], column))
                return i;
        return -1;
    }

    private long Number(string column, object? value)
    {
        if (!SqlValues.TryNumber(value, out var number))
            NotRead(column, value);
        return number;
    }

    private void NotRead(string column, object? value)
    {
        var problem = $"The value {(value as UnknownSqlThing)?.Raw ?? value} of {column} is not known before the SQL runs, so this is not checked: try it with a number";
        if (!problems.Contains(problem))
            problems.Add(problem);
    }

    private void AddLine(IReadOnlyList<string> columns, IReadOnlyList<object> row)
    {
        int entry = IndexOf(columns, "entryorguid");
        if (entry >= 0 && !SqlValues.TryNumber(row[entry], out _))
        {
            NotRead("entryorguid", row[entry]);
            return;
        }
        var line = new AbstractSmartScriptLine { EventChance = DefaultChance };
        for (int i = 0; i < columns.Count; ++i)
            Set(line, columns[i], row[i]);
        line.LineId = line.Id;
        var key = new SmartSqlKey(line.EntryOrGuid, (SmartScriptType)line.ScriptSourceType);
        if (!scripts.TryGetValue(key, out var lines))
            scripts[key] = lines = [];
        if (lines.Exists(other => other.Id == line.Id && Equals(other.Difficulties, line.Difficulties)))
            problems.Add($"{key} has the row id {line.Id} twice");
        lines.Add(line);
    }

    private void Set(AbstractSmartScriptLine line, string column, object? value)
    {
        switch (column.ToLowerInvariant())
        {
            case "entryorguid": line.EntryOrGuid = (int)Number(column, value); break;
            case "source_type": line.ScriptSourceType = (int)Number(column, value); break;
            case "id": line.Id = (int)Number(column, value); break;
            case "link": line.Link = (int)Number(column, value); break;
            case "event_type": line.EventType = (int)Number(column, value); break;
            case "event_phase_mask": line.EventPhaseMask = (int)Number(column, value); break;
            case "event_chance": line.EventChance = (int)Number(column, value); break;
            case "event_flags": line.EventFlags = (int)Number(column, value); break;
            case "event_param1": line.EventParam1 = Number(column, value); break;
            case "event_param2": line.EventParam2 = Number(column, value); break;
            case "event_param3": line.EventParam3 = Number(column, value); break;
            case "event_param4": line.EventParam4 = Number(column, value); break;
            case "event_param5": line.EventParam5 = Number(column, value); break;
            case "event_param6": line.EventParam6 = Number(column, value); break;
            case "event_param_string": line.EventStringParam = value as string; break;
            case "action_type": line.ActionType = (int)Number(column, value); break;
            case "action_param1": line.ActionParam1 = Number(column, value); break;
            case "action_param2": line.ActionParam2 = Number(column, value); break;
            case "action_param3": line.ActionParam3 = Number(column, value); break;
            case "action_param4": line.ActionParam4 = Number(column, value); break;
            case "action_param5": line.ActionParam5 = Number(column, value); break;
            case "action_param6": line.ActionParam6 = Number(column, value); break;
            case "action_param7": line.ActionParam7 = Number(column, value); break;
            case "action_param_string": line.ActionStringParam = value as string; break;
            case "target_type": line.TargetType = (int)Number(column, value); break;
            case "target_param1": line.TargetParam1 = Number(column, value); break;
            case "target_param2": line.TargetParam2 = Number(column, value); break;
            case "target_param3": line.TargetParam3 = Number(column, value); break;
            case "target_param4": line.TargetParam4 = Number(column, value); break;
            case "target_param_string": line.TargetStringParam = value as string; break;
            case "target_x": line.TargetX = SqlValues.Decimal(value); break;
            case "target_y": line.TargetY = SqlValues.Decimal(value); break;
            case "target_z": line.TargetZ = SqlValues.Decimal(value); break;
            case "target_o": line.TargetO = SqlValues.Decimal(value); break;
            case "comment": line.Comment = value as string ?? ""; break;
        }
    }
}
