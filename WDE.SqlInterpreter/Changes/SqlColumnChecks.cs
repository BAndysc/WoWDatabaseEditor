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

    /// <param name="queries">of the SQL</param>
    /// <param name="executor">of the database</param>
    public static async Task<IEnumerable<string>> ProblemsOf(IReadOnlyList<IBaseQuery> queries, IMySqlExecutor executor)
    {
        var existing = (await executor.GetTables()).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var columns = new Dictionary<string, IReadOnlySet<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var table in TablesOf(queries).Where(existing.Contains))
            columns[table] = (await executor.GetTableColumns(table)).Select(c => c.ColumnName).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return ProblemsOf(queries, columns);
    }

    /// <param name="queries">of the SQL</param>
    public static IReadOnlySet<string> TablesOf(IEnumerable<IBaseQuery> queries) =>
        queries.Select(TableOf).OfType<string>().ToHashSet(StringComparer.OrdinalIgnoreCase);

    /// <param name="queries">of the SQL</param>
    /// <param name="columnsOf">the columns of the tables in the database, the tables which it doesn't have are missing</param>
    public static IEnumerable<string> ProblemsOf(IReadOnlyList<IBaseQuery> queries, IReadOnlyDictionary<string, IReadOnlySet<string>> columnsOf)
    {
        foreach (var table in TablesOf(queries).Where(t => !columnsOf.ContainsKey(t)))
            yield return $"The database has no table {table}: the statement fails, and mostly all after it are not run";

        var missing = from query in queries
            let table = TableOf(query)
            where table != null && columnsOf.ContainsKey(table)
            from column in ColumnsOf(query)
            where !columnsOf[table].Contains(column)
            select new Used(table.ToLowerInvariant(), column.ToLowerInvariant());
        foreach (var table in missing.Distinct().GroupBy(u => u.Table))
            yield return $"The table {table.Key} of this database has no column {string.Join(", ", table.Select(u => u.Column))}: the statement fails, and mostly all after it are not run";
    }

    /// <returns>null = of another database</returns>
    private static string? TableOf(IBaseQuery query)
    {
        DatabaseTable? table = query switch
        {
            InsertQuery insert => insert.TableName,
            UpdateQuery update => update.TableName,
            DeleteQuery delete => delete.TableName,
            _ => null
        };
        return table is { Database: DataDatabaseType.World, Table: var name } ? name : null;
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
