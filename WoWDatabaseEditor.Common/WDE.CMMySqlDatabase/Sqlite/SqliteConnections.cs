using System;
using System.Collections.Generic;
using System.Data;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Microsoft.Data.Sqlite;
using WDE.MySqlDatabaseCommon.Database;
using WDE.MySqlDatabaseCommon.Providers;

namespace WDE.CMMySqlDatabase.Sqlite;

/// <summary>Opens database files and runs queries written for MySQL in them</summary>
public static class SqliteConnections
{
    // The server can have the same file open. A statement waits this long for the server to finish writing
    private const int BusyTimeoutSeconds = 10;

    /// <summary>There is no "create": a wrong path would give an empty database</summary>
    public static string ConnectionString(string? file) => new SqliteConnectionStringBuilder
    {
        DataSource = file ?? "",
        Mode = SqliteOpenMode.ReadWrite,
        DefaultTimeout = BusyTimeoutSeconds,
        // a pooled connection would keep the file open (and locked for deleting on Windows) after the last query
        Pooling = false
    }.ConnectionString;

    /// <summary>What SQLite itself says about a wrong path is not very helpful</summary>
    public static void ThrowIfMissing(IDbAccess access)
    {
        if (access.UseSqlite)
            ThrowIfMissing(access.SqliteFile);
    }

    private static void ThrowIfMissing(string? file)
    {
        if (!File.Exists(file))
            throw new FileNotFoundException($"The database file {file} doesn't exist");
    }

    public static async Task<SqliteConnection> Open(string connectionString)
    {
        ThrowIfMissing(new SqliteConnectionStringBuilder(connectionString).DataSource);
        var connection = new SqliteConnection(connectionString);
        try
        {
            await connection.OpenAsync();
            AddMySqlFunctions(connection);
        }
        catch
        {
            await connection.DisposeAsync();
            throw;
        }
        return connection;
    }

    /// <summary>Runs all the statements and returns the rows of the last one which has any</summary>
    public static async Task<DatabaseSelectResult> Execute(SqliteConnection connection, SqliteTransaction? transaction, string script)
    {
        // names -> values of the session variables
        var variables = new Dictionary<string, object>();
        DatabaseSelectResult? result = null;
        foreach (var statement in MySqlToSqliteTranslator.Translate(script))
        {
            await using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = statement.Sql;
            foreach (var variable in statement.Variables)
                command.Parameters.AddWithValue(variable, variables.TryGetValue(variable, out var value) ? value : DBNull.Value);

            await using var reader = await command.ExecuteReaderAsync();
            if (statement.AssignedVariable != null)
            {
                object assigned = DBNull.Value;
                while (await reader.ReadAsync())
                    assigned = reader.GetValue(0);
                variables[statement.AssignedVariable] = assigned;
            }
            else if (reader.FieldCount > 0)
                result = Read(reader);
        }
        return result ?? new DatabaseSelectResult(Array.Empty<string>(), Array.Empty<Type>(), new List<object?[]>());
    }

    private static DatabaseSelectResult Read(IDataReader reader)
    {
        var columns = new string[reader.FieldCount];
        var types = new Type[reader.FieldCount];
        for (int i = 0; i < columns.Length; ++i)
        {
            columns[i] = reader.GetName(i);
            types[i] = reader.GetFieldType(i);
        }

        var rows = new List<object?[]>();
        while (reader.Read())
        {
            var row = new object?[columns.Length];
            for (int i = 0; i < row.Length; ++i)
                row[i] = reader.IsDBNull(i) ? null : reader.GetValue(i);
            rows.Add(row);
        }
        return new DatabaseSelectResult(columns, types, rows);
    }

    /// <summary>Functions of MySQL which SQLite doesn't have, or has with another meaning</summary>
    private static void AddMySqlFunctions(SqliteConnection connection)
    {
        connection.CreateFunction("concat", (object?[] args) =>
            args.Any(IsNull) ? null : string.Concat(args.Select(ToText)), isDeterministic: true);
        connection.CreateFunction("if", (object?[] args) => args.Length == 3 ? IsTrue(args[0]) ? args[1] : args[2]
            : throw new ArgumentException("IF() has 3 arguments"), isDeterministic: true);
        connection.CreateFunction("greatest", (object?[] args) => Extreme(args, 1), isDeterministic: true);
        connection.CreateFunction("least", (object?[] args) => Extreme(args, -1), isDeterministic: true);
        connection.CreateFunction("regexp", (string? pattern, string? text) =>
            pattern == null || text == null ? (bool?)null : Regex.IsMatch(text, pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant), isDeterministic: true);
        connection.CreateFunction("rand", () => Random.Shared.NextDouble());
        connection.CreateFunction("now", () => ToDateTime(DateTime.Now));
        connection.CreateFunction("unix_timestamp", () => DateTimeOffset.UtcNow.ToUnixTimeSeconds());
        connection.CreateFunction("unix_timestamp", (string? time) =>
            DateTime.TryParse(time, CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out var parsed) ? new DateTimeOffset(parsed).ToUnixTimeSeconds()
            : time == null ? (long?)null : 0, isDeterministic: true);
        connection.CreateFunction("from_unixtime", (long time) => ToDateTime(DateTimeOffset.FromUnixTimeSeconds(time).LocalDateTime), isDeterministic: true);
        var name = connection.DataSource;
        connection.CreateFunction("database", () => name, isDeterministic: true);
    }

    private static string ToDateTime(DateTime time) => time.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);

    private static bool IsNull(object? value) => value is null or DBNull;

    private static string ToText(object? value) => Convert.ToString(value, CultureInfo.InvariantCulture) ?? "";

    private static bool IsTrue(object? value) => value switch
    {
        null or DBNull => false,
        string text => double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var number) && number != 0,
        _ => Convert.ToDouble(value, CultureInfo.InvariantCulture) != 0
    };

    private static object? Extreme(object?[] args, int sign)
    {
        if (args.Any(IsNull))
            return null;
        bool texts = args.Any(a => a is string);
        return args.Aggregate((a, b) =>
        {
            int order = texts
                ? string.Compare(ToText(a), ToText(b), StringComparison.OrdinalIgnoreCase)
                : a is long x && b is long y ? x.CompareTo(y)
                : Convert.ToDouble(a, CultureInfo.InvariantCulture).CompareTo(Convert.ToDouble(b, CultureInfo.InvariantCulture));
            return order * sign >= 0 ? a : b;
        });
    }
}
