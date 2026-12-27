using System.Data;
using System.Data.Common;
using System.Threading;
using System.Threading.Tasks;
using LinqToDB.Common;
using LinqToDB.Interceptors;

namespace WDE.CMMySqlDatabase.Sqlite;

/// <summary>
/// "Asynchronous" methods of SQLite do all the work before they return, which would block the UI. When the query starts in
/// a worker thread, linq2db reads its rows there as well, because it doesn't come back to the context it was called from.
/// </summary>
public class SqliteWorkerThreadInterceptor : CommandInterceptor
{
    public static readonly SqliteWorkerThreadInterceptor Instance = new();

    public override DbCommand CommandInitialized(CommandEventData eventData, DbCommand command)
    {
        SqliteConnectionPool.KeepOpen();
        return command;
    }

    public override Task<Option<DbDataReader>> ExecuteReaderAsync(CommandEventData eventData, DbCommand command,
        CommandBehavior commandBehavior, Option<DbDataReader> result, CancellationToken cancellationToken) =>
        Task.Run(() => Option<DbDataReader>.Some(command.ExecuteReader(commandBehavior)), cancellationToken);

    public override Task<Option<object?>> ExecuteScalarAsync(CommandEventData eventData, DbCommand command,
        Option<object?> result, CancellationToken cancellationToken) =>
        Task.Run(() => Option<object?>.Some(command.ExecuteScalar()), cancellationToken);
}
