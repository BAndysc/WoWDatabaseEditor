using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using WDE.Common.Database;
using WDE.Common.Managers;
using WDE.Common.Parameters;
using WDE.DbScriptsEditor.Data;
using WDE.DbScriptsEditor.Editor;
using WDE.DbScriptsEditor.Mcp;
using WDE.DbScriptsEditor.Models;
using WDE.Module.Attributes;
using WDE.SqlInterpreter.Changes;

namespace WDE.DbScriptsEditor.Providers;

/// <summary>The dbscripts of SQL.</summary>
[AutoRegister]
[SingleInstance]
public class DbScriptSqlReader(Lazy<IDbScriptDatabaseProvider> scripts,
    Lazy<IDbScriptDataManager> dataManager,
    Lazy<IParameterFactory> parameterFactory,
    Lazy<IDatabaseProvider> database) : ISqlScriptReader
{
    /// <summary>Their points start a script when the creature is there.</summary>
    private static readonly string[] PathTables = ["creature_movement", "creature_movement_template", "waypoint_path"];
    private const int MaxShown = 10;

    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web) { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull, Converters = { new JsonStringEnumConverter() } };

    public async Task<IReadOnlyList<SqlScript>> Read(SqlChanges sql, CancellationToken token)
    {
        var result = new List<SqlScript>();
        foreach (var type in Enum.GetValues<DbScriptType>())
        {
            var table = DbScriptTypes.TableName(type);
            foreach (var added in sql.RowsOf(table).Select(LineOf).GroupBy(l => l.Id))
            {
                token.ThrowIfCancellationRequested();
                List<IDbScriptLine> lines = [.. added, .. (await scripts.Value.GetScript(type, added.Key)).Where(line => !sql.Deletes(table, column => ValueOf(line, column)))];
                var script = new EditableDbScript(type, added.Key, dataManager.Value, parameterFactory.Value);
                script.Load(lines);
                List<DbScriptProblem> problems =
                [
                    .. DbScriptValidateTool.InspectScript(script),
                    .. await DbScriptValidateTool.MissingReferences(script, database.Value, scripts.Value, type == DbScriptType.Relay ? added.Key : null, sql)
                ];
                var arguments = new DbScriptUpdateInput { Type = type, Id = added.Key, Rows = DbScriptValidateTool.RowsToJson(script) };
                result.Add(new SqlScript($"{table} {added.Key}", "dbscript_update", JsonSerializer.SerializeToElement(arguments, Options),
                    [.. problems.Select(p => new SqlProblem { Severity = p.Severity, Message = p.Message, At = p.Step })]));
            }
        }
        return result;
    }

    public async Task<IReadOnlyList<SqlProblem>> CheckOthers(SqlChanges sql)
    {
        var table = DbScriptTypes.TableName(DbScriptType.CreatureMovement);
        var started = PathTables.SelectMany(sql.RowsOf).Select(row => row.Number("ScriptId")).Where(id => id > 0).ToHashSet();
        started.ExceptWith(sql.RowsOf(table).Select(row => row.Number("id")));
        List<long> missing = [];
        foreach (var id in started.Order())
            if ((await scripts.Value.GetScript(DbScriptType.CreatureMovement, (uint)id)).All(line => sql.Deletes(table, column => ValueOf(line, column))))
                missing.Add(id);
        return missing.Count == 0 ? [] : [SqlProblem.Of(DiagnosticSeverity.Error,
            $"Points of paths start scripts which {table} doesn't have: {string.Join(", ", missing.Take(MaxShown))}{(missing.Count > MaxShown ? "..." : "")}. Nothing happens there")];
    }

    private static long? ValueOf(IDbScriptLine line, string column) => column switch
    {
        "id" => line.Id,
        "delay" => line.Delay,
        "priority" => line.Priority,
        "command" => line.Command,
        "buddy_entry" => line.BuddyEntry,
        _ => null
    };

    private static AbstractDbScriptLine LineOf(SqlRow row) => new()
    {
        Id = (uint)row.Number("id"), Delay = (uint)row.Number("delay"), Priority = (uint)row.Number("priority"), Command = (uint)row.Number("command"),
        DataLong = (uint)row.Number("datalong"), DataLong2 = (uint)row.Number("datalong2"), DataLong3 = (uint)row.Number("datalong3"),
        BuddyEntry = (uint)row.Number("buddy_entry"), SearchRadius = (uint)row.Number("search_radius"), DataFlags = (uint)row.Number("data_flags"),
        DataInt = (int)row.Number("dataint"), DataInt2 = (int)row.Number("dataint2"), DataInt3 = (int)row.Number("dataint3"), DataInt4 = (int)row.Number("dataint4"),
        DataFloat = row.Decimal("datafloat"), X = row.Decimal("x"), Y = row.Decimal("y"), Z = row.Decimal("z"), O = row.Decimal("o"), Speed = row.Decimal("speed"),
        ConditionId = (uint)row.Number("condition_id"), Comments = row.Text("comments")
    };
}
