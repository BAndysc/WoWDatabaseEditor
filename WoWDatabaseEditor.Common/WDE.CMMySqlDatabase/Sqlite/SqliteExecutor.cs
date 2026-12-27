using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.Data.Sqlite;
using Prism.Events;
using WDE.Common.Database;
using WDE.Common.Events;
using WDE.Common.Tasks;
using WDE.MySqlDatabaseCommon.Database;
using WDE.MySqlDatabaseCommon.Providers;
using WDE.MySqlDatabaseCommon.Services;
using WDE.SqlInterpreter;
using WDE.SqlQueryGenerator;

namespace WDE.CMMySqlDatabase.Sqlite;

/// <summary>Runs the queries of the editor in a world database which is an SQLite file</summary>
public class SqliteExecutor : IMySqlExecutor
{
    private readonly string connectionString;
    private readonly IDatabaseProvider databaseProvider;
    private readonly IQueryEvaluator queryEvaluator;
    private readonly IEventAggregator eventAggregator;
    private readonly IMainThread mainThread;
    private readonly DatabaseLogger databaseLogger;

    public SqliteExecutor(IWorldDatabaseSettingsProvider settings,
        IDatabaseProvider databaseProvider,
        IQueryEvaluator queryEvaluator,
        IEventAggregator eventAggregator,
        IMainThread mainThread,
        DatabaseLogger databaseLogger)
    {
        connectionString = SqliteConnections.ConnectionString(settings.Settings.SqliteFile);
        this.databaseProvider = databaseProvider;
        this.queryEvaluator = queryEvaluator;
        this.eventAggregator = eventAggregator;
        this.mainThread = mainThread;
        this.databaseLogger = databaseLogger;
    }

    public bool IsConnected => databaseProvider.IsConnected;

    public Task ExecuteSql(IQuery query, bool rollback = false) => ExecuteSql(query.QueryString, rollback);

    public async Task ExecuteSql(string query, bool rollback = false)
    {
        if (string.IsNullOrWhiteSpace(query) || !IsConnected)
            return;

        databaseLogger.Log(query, null, TraceLevel.Info, QueryType.WriteQuery);
        await SqliteWriter.Write(connectionString, query, rollback);

        foreach (var tableName in queryEvaluator.Extract(query).Select(q => q.TableName).Distinct())
            mainThread.Dispatch(() => eventAggregator.GetEvent<DatabaseTableChanged>().Publish(tableName));
    }

    public async Task<IDatabaseSelectResult> ExecuteSelectSql(string query)
    {
        if (string.IsNullOrEmpty(query) || !IsConnected)
            return new EmptyDatabaseSelectResult();

        databaseLogger.Log(query, null, TraceLevel.Info, QueryType.ReadQuery);
        using var writeLock = await DatabaseLock.WriteLock();
        // SQLite does all the work before its asynchronous methods return
        return await Task.Run(async () =>
        {
            await using var connection = await SqliteWriter.OpenOrThrow(connectionString);
            try
            {
                return await SqliteConnections.Execute(connection, null, query);
            }
            catch (Exception e)
            {
                throw new IMySqlExecutor.QueryFailedDatabaseException(e.Message, e);
            }
        });
    }

    public async Task<IList<string>> GetTables()
    {
        var tables = await ExecuteSelectSql("SHOW TABLES");
        return tables.Select(row => tables.Value<string>(row, 0)!).ToList();
    }

    public async Task<IList<MySqlDatabaseColumn>> GetTableColumns(string table)
    {
        var result = await ExecuteSelectSql($"SELECT name, type, `notnull` = 0, dflt_value, pk > 0 FROM pragma_table_info({table.ToSql()})");
        var columns = new List<MySqlDatabaseColumn>();
        foreach (var row in result)
        {
            // e.g. `varchar(200)`
            var type = result.Value<string>(row, 1)!.ToLowerInvariant();
            int size = type.IndexOf('(');
            var column = new MySqlDatabaseColumn
            {
                ColumnName = result.Value<string>(row, 0)!,
                DatabaseType = (size < 0 ? type : type[..size]).Trim(),
                Nullable = result.Value<long>(row, 2) != 0,
                PrimaryKey = result.Value<long>(row, 4) != 0
            };
            // it is an SQL expression: '0', 'text' or NULL
            var defaultValue = result.Value<string>(row, 3)?.Trim('\'');
            if (defaultValue == "NULL")
                defaultValue = null;

            if (type.Contains("int"))
            {
                // the files don't say which columns are unsigned
                column.ManagedType = typeof(long);
                if (long.TryParse(defaultValue, out var number))
                    column.DefaultValue = number;
            }
            else if (type.Contains("char") || type.Contains("text"))
            {
                column.ManagedType = typeof(string);
                column.DefaultValue = defaultValue;
            }
            else if (type.Contains("float") || type.Contains("double") || type.Contains("decimal") || type.Contains("real"))
            {
                column.ManagedType = typeof(float);
                if (float.TryParse(defaultValue, NumberStyles.Float, CultureInfo.InvariantCulture, out var number))
                    column.DefaultValue = number;
            }
            columns.Add(column);
        }
        return columns;
    }
}

/// <summary>Runs the queries of the editor in a login database which is an SQLite file</summary>
public class SqliteAuthExecutor : IAuthMySqlExecutor
{
    private readonly string connectionString;
    private readonly IAuthDatabaseProvider databaseProvider;
    private readonly DatabaseLogger databaseLogger;

    public SqliteAuthExecutor(IAuthDatabaseSettingsProvider settings, IAuthDatabaseProvider databaseProvider, DatabaseLogger databaseLogger)
    {
        connectionString = SqliteConnections.ConnectionString(settings.Settings.SqliteFile);
        this.databaseProvider = databaseProvider;
        this.databaseLogger = databaseLogger;
    }

    public bool IsConnected => databaseProvider.IsConnected;

    public async Task ExecuteSql(string query)
    {
        if (string.IsNullOrEmpty(query) || !IsConnected)
            return;

        databaseLogger.Log(query, null, TraceLevel.Info, QueryType.WriteQuery);
        await SqliteWriter.Write(connectionString, query, false);
    }
}

internal static class SqliteWriter
{
    public static async Task<SqliteConnection> OpenOrThrow(string connectionString)
    {
        try
        {
            return await SqliteConnections.Open(connectionString);
        }
        catch (Exception e)
        {
            throw new IMySqlExecutor.CannotConnectToDatabaseException(e);
        }
    }

    /// <summary>The whole query is one transaction: it is executed completely or not at all</summary>
    public static async Task Write(string connectionString, string query, bool rollback)
    {
        using var writeLock = await DatabaseLock.WriteLock();
        await Task.Run(async () =>
        {
            await using var connection = await OpenOrThrow(connectionString);
            try
            {
                // rolled back when it is disposed without a commit
                await using var transaction = connection.BeginTransaction();
                await SqliteConnections.Execute(connection, transaction, query);
                if (!rollback)
                    await transaction.CommitAsync();
            }
            catch (Exception e)
            {
                throw new IMySqlExecutor.QueryFailedDatabaseException(e.Message, e);
            }
        });
    }
}
