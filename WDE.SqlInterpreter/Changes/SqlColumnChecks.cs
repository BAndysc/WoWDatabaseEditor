using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using WDE.Common.Database;
using WDE.Common.Services.QueryParser.Models;

namespace WDE.SqlInterpreter.Changes;

/// <summary>Statements which the database refuses, because the core has other tables or columns.</summary>
public static class SqlColumnChecks
{
    private readonly record struct Used(string Table, string Column);

    /// <param name="sql">with the statements</param>
    /// <param name="executor">of the database</param>
    public static async Task<IEnumerable<string>> ProblemsOf(SqlChanges sql, IMySqlExecutor executor)
    {
        var existing = (await executor.GetTables()).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var columns = new Dictionary<string, IReadOnlySet<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var table in TablesOf(sql).Where(existing.Contains))
            columns[table] = (await executor.GetTableColumns(table)).Select(c => c.ColumnName).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return ProblemsOf(sql, columns);
    }

    private static IReadOnlySet<string> TablesOf(SqlChanges sql) => StatementsOf(sql).Select(s => s.Table).ToHashSet(StringComparer.OrdinalIgnoreCase);

    private readonly record struct Statement(string Table, IEnumerable<string> Columns);

    /// <summary>The ones for the world database.</summary>
    private static IEnumerable<Statement> StatementsOf(SqlChanges sql) =>
    [
        .. sql.Queries.Where(q => q.TableName.Database == DataDatabaseType.World).Select(q => new Statement(q.TableName.Table, ColumnsOf(q))),
        .. sql.Filtered.Where(s => s.Table.Database == DataDatabaseType.World).Select(s => new Statement(s.Table.Table, [.. (s.Updates ?? []).Select(u => u.ColumnName), .. s.Filter.Columns]))
    ];

    /// <param name="sql">with the statements</param>
    /// <param name="columnsOf">the columns of the tables in the database, the tables which it doesn't have are missing</param>
    public static IEnumerable<string> ProblemsOf(SqlChanges sql, IReadOnlyDictionary<string, IReadOnlySet<string>> columnsOf)
    {
        foreach (var table in TablesOf(sql).Where(t => !columnsOf.ContainsKey(t)))
            yield return $"The database has no table {table}: the statement fails, and mostly all after it are not run";

        var missing = from statement in StatementsOf(sql)
            where columnsOf.ContainsKey(statement.Table)
            from column in statement.Columns
            where !columnsOf[statement.Table].Contains(column)
            select new Used(statement.Table.ToLowerInvariant(), column.ToLowerInvariant());
        foreach (var table in missing.Distinct().GroupBy(u => u.Table))
            yield return $"The table {table.Key} of this database has no column {string.Join(", ", table.Select(u => u.Column))}: the statement fails, and mostly all after it are not run";
    }

    private static IEnumerable<string> ColumnsOf(IBaseQuery query) => query switch
    {
        InsertQuery insert => insert.Columns,
        UpdateQuery update => [.. update.Updates.Select(u => u.ColumnName), .. ColumnsOf(update.Where)],
        DeleteQuery delete => ColumnsOf(delete.Where),
        _ => []
    };

    private static IEnumerable<string> ColumnsOf(WhereCondition where) => where.Conditions.SelectMany(c => c.Columns);
}
