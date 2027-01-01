using System;
using System.Collections.Generic;
using System.Linq;
using WDE.Common.Database;
using WDE.Common.Services.QueryParser.Models;

namespace WDE.SqlInterpreter.Changes;

/// <summary>What SQL statements would do to the world database.</summary>
public sealed class SqlChanges
{
    private readonly IReadOnlyList<string> notUnderstood;

    public SqlChanges(IReadOnlyList<IBaseQuery> queries, IReadOnlyList<string> notUnderstood)
    {
        Queries = queries;
        this.notUnderstood = notUnderstood;
    }

    public static SqlChanges Read(IQueryEvaluator evaluator, string sql)
    {
        var queries = evaluator.Extract(sql, out var notUnderstood);
        return new SqlChanges(queries, notUnderstood);
    }

    public IReadOnlyList<IBaseQuery> Queries { get; }

    private const int MaxStatementLength = 120;

    /// <summary>The beginnings of the statements which were not read.</summary>
    public IReadOnlyList<string> NotUnderstood => [.. notUnderstood.Select(s => s.Length > MaxStatementLength ? s[..MaxStatementLength] + "..." : s)];

    /// <summary>A statement which was not read has the number: it can change what belongs to it.</summary>
    public bool IsUnsureAbout(long number) => notUnderstood.Any(s => s.Contains(number.ToString()));

    /// <summary>The rows which the SQL adds to the table.</summary>
    public IEnumerable<SqlRow> RowsOf(string table) => Queries.OfType<InsertQuery>().Where(q => IsTable(q, table)).SelectMany(q => q.Inserts.Select(row => new SqlRow(q.Columns, row)));

    public IEnumerable<DeleteQuery> DeletesOf(string table) => Queries.OfType<DeleteQuery>().Where(q => IsTable(q, table));

    /// <summary>The SQL deletes the row of the database.</summary>
    /// <param name="table">of the row</param>
    /// <param name="valueOf">a column of the row (in lower case), null = not known</param>
    public bool Deletes(string table, Func<string, long?> valueOf) => DeletesOf(table).SelectMany(q => q.Where.Conditions).Any(c => Matches(c, valueOf));

    /// <summary>The last value which an UPDATE gives to the column, null = none does.</summary>
    /// <param name="table">of the row</param>
    /// <param name="column">which is changed</param>
    /// <param name="valueOf">a column of the row (in lower case), null = not known</param>
    public object? UpdatedValue(string table, string column, Func<string, long?> valueOf) => Queries.OfType<UpdateQuery>()
        .Where(q => IsTable(q, table) && q.Where.Conditions.Any(c => Matches(c, valueOf)))
        .SelectMany(q => q.Updates).LastOrDefault(u => u.ColumnName.Equals(column, StringComparison.OrdinalIgnoreCase))?.Value;

    private static bool Matches(EqualityWhereCondition condition, Func<string, long?> valueOf)
    {
        for (int i = 0; i < condition.Columns.Length; ++i)
            if (!SqlValues.TryNumber(condition.Values[i], out var number) || valueOf(condition.Columns[i].ToLowerInvariant()) != number)
                return false;
        return condition.Columns.Length > 0;
    }

    private static bool IsTable(IBaseQuery query, string table) => query.TableName.Database == DataDatabaseType.World && query.TableName.Table.Equals(table, StringComparison.OrdinalIgnoreCase);
}
