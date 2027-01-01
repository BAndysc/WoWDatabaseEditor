using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using WDE.Common.Database;
using WDE.Common.Services.Mcp;
using WDE.Common.Services.QueryParser.Models;
using WDE.Module.Attributes;
using WDE.PacketViewer.Extraction.Drafts.Models;
using WDE.SqlInterpreter;
using WDE.SqlInterpreter.Changes;

namespace WDE.PacketViewer.Extraction.Verification;

/// <param name="Scripts">of the SQL, and the rows which they need</param>
/// <param name="Notes">what was not read</param>
public readonly record struct ReadSql(ScriptDrafts Scripts, IReadOnlyList<string> Notes);

/// <summary>Reads SQL with scripts as if they were drafts for the script tools, so a finished file can be compared with a sniff.</summary>
[AutoRegister]
[SingleInstance]
public class SqlDrafts(Lazy<IQueryEvaluator> evaluator, Lazy<IEnumerable<ISqlScriptReader>> readers, Lazy<IMySqlExecutor> executor)
{
    /// <param name="sql">null = none</param>
    /// <param name="others">drafts which are there already</param>
    /// <param name="token">cancels it</param>
    public async Task<ReadSql> Join(string? sql, ScriptDrafts others, CancellationToken token)
    {
        if (string.IsNullOrWhiteSpace(sql))
            return new ReadSql(others, []);
        var changes = SqlChanges.Read(evaluator.Value, sql);
        List<ToolCall> calls = [.. others.All];
        foreach (var reader in readers.Value)
            calls.AddRange((await reader.Read(changes, token)).Select(s => new ToolCall(s.Tool, s.Arguments)));
        int scripts = calls.Count;
        var columns = new Dictionary<string, IReadOnlyList<MySqlDatabaseColumn>>(StringComparer.OrdinalIgnoreCase);
        foreach (var query in changes.Queries.Where(q => q.TableName.Database == DataDatabaseType.World))
        {
            token.ThrowIfCancellationRequested();
            var table = query.TableName.Table.ToLowerInvariant();
            if (!columns.TryGetValue(table, out var all))
                columns[table] = all = executor.Value.IsConnected ? [.. await executor.Value.GetTableColumns(table)] : [];
            if (query is InsertQuery insert)
                calls.Add(new ToolCall(ScriptTools.TableChange, InsertOf(table, insert, all)));
            else if (query is UpdateQuery update)
                calls.AddRange(UpdatesOf(table, update, all).Select(u => new ToolCall(ScriptTools.TableChange, u)));
        }
        if (calls.Count == 0)
            throw new McpToolException("The SQL has no INSERT or UPDATE which can be read");
        List<string> notes = [];
        if (scripts == others.All.Count)
            notes.Add("The SQL adds no script: the ones of the editor and the database are compared");
        if (changes.NotUnderstood is { Count: > 0 } left)
            notes.Add($"These statements of the SQL are not read, so what they delete can still be in the comparison: {string.Join("; ", left)}");
        return new ReadSql(new ScriptDrafts(calls), notes);
    }

    private static JsonElement InsertOf(string table, InsertQuery insert, IReadOnlyList<MySqlDatabaseColumn> columns)
    {
        var rows = new JsonArray();
        foreach (var values in insert.Inserts)
        {
            var row = new JsonObject();
            foreach (var column in columns)
                if (!insert.Columns.Contains(column.ColumnName, StringComparer.OrdinalIgnoreCase))
                    row[column.ColumnName] = DefaultOf(column);
            for (int i = 0; i < insert.Columns.Count; ++i)
                row[NameOf(insert.Columns[i], columns)] = ValueOf(values[i]);
            rows.Add(row);
        }
        return DraftJson.ToElement(new TableInsertDraft<JsonNode?>(table, rows.ToList()));
    }

    /// <summary>Only the numbers, of rows which the SQL names by their whole key.</summary>
    private static IEnumerable<JsonElement> UpdatesOf(string table, UpdateQuery update, IReadOnlyList<MySqlDatabaseColumn> columns)
    {
        var key = columns.Where(c => c.PrimaryKey).Select(c => c.ColumnName).ToList();
        var fields = new Dictionary<string, long>();
        foreach (var change in update.Updates)
            if (change.Value is long number)
                fields[NameOf(change.ColumnName, columns)] = number;
        if (key.Count == 0 || fields.Count == 0)
            yield break;
        foreach (var condition in update.Where.Conditions)
            if (condition.Columns.Length == key.Count && key.Select(k => ValueOf(condition, k)).ToList() is var values && values.TrueForAll(v => v.HasValue))
                yield return DraftJson.ToElement(new TableUpdateDraft<long>(table, [.. values.Select(v => v!.Value)], fields));
    }

    private static long? ValueOf(EqualityWhereCondition condition, string column)
    {
        int index = Array.FindIndex(condition.Columns, c => c.Equals(column, StringComparison.OrdinalIgnoreCase));
        return index >= 0 && SqlValues.TryNumber(condition.Values[index], out var number) ? number : null;
    }

    /// <summary>As the database writes it.</summary>
    private static string NameOf(string column, IReadOnlyList<MySqlDatabaseColumn> columns) =>
        columns.Select(c => c.ColumnName).FirstOrDefault(c => c.Equals(column, StringComparison.OrdinalIgnoreCase)) ?? column;

    private static JsonNode? DefaultOf(MySqlDatabaseColumn column) => IsText(column) ? column.DefaultValue?.ToString() ?? "" : SqlValues.Decimal(column.DefaultValue?.ToString()) is var number && number == (long)number ? (long)number : number;

    private static bool IsText(MySqlDatabaseColumn column) => column.ManagedType == typeof(string) || column.DatabaseType.Contains("char", StringComparison.OrdinalIgnoreCase) || column.DatabaseType.Contains("text", StringComparison.OrdinalIgnoreCase);

    private static JsonNode? ValueOf(object? value) => value switch
    {
        long number => number,
        ulong number => number,
        float number => number,
        string text => text,
        _ => SqlValues.TryNumber(value, out var number) && value != null ? number : null
    };
}
