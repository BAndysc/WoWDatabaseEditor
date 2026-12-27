using System;
using System.Threading;
using Microsoft.Data.Sqlite;

namespace WDE.CMMySqlDatabase.Sqlite;

/// <summary>
/// A new connection reads the whole schema of the database again, which takes longer than most queries: connections are
/// reused. But an open connection locks the file for deleting on Windows, so they are closed soon after the last query.
/// </summary>
internal static class SqliteConnectionPool
{
    private static readonly TimeSpan CloseAfter = TimeSpan.FromSeconds(3);

    private static readonly Timer CloseTimer = new(_ => SqliteConnection.ClearAllPools());

    /// <summary>To be called with each query</summary>
    public static void KeepOpen() => CloseTimer.Change(CloseAfter, Timeout.InfiniteTimeSpan);
}
