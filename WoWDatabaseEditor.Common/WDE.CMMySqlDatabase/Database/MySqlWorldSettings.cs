using System.Collections.Generic;
using System.Linq;
using LinqToDB;
using LinqToDB.Configuration;
using WDE.CMMySqlDatabase.Sqlite;
using WDE.MySqlDatabaseCommon.Providers;

namespace WDE.CMMySqlDatabase.Database
{
    public class MySqlWorldSettings : ILinqToDBSettings, IMySqlWorldConnectionStringProvider
    {
        private readonly IDbAccess worldAccess;
        private readonly IDbAccess authAccess;

        public MySqlWorldSettings(IDbAccess worldAccess, IDbAccess authAccess)
        {
            this.worldAccess = worldAccess;
            this.authAccess = authAccess;
            DatabaseName = worldAccess.Database ?? "";
            ConnectionStrings = new[]
            {
                new ConnectionStringSettings
                {
                    Name = "CMaNGOS-WoTLK-World",
                    ProviderName = Provider(worldAccess),
                    ConnectionString = ConnectionString
                },
                new ConnectionStringSettings
                {
                    Name = "CMaNGOS-WoTLK-Auth",
                    ProviderName = Provider(authAccess),
                    ConnectionString = AuthConnectionString
                }
            };
        }

        private static string Provider(IDbAccess access) => access.UseSqlite ? ProviderName.SQLiteMS : "MySqlConnector";

        public IEnumerable<IDataProviderSettings> DataProviders => Enumerable.Empty<IDataProviderSettings>();

        public string DefaultConfiguration => "MySqlConnector";
        public string DefaultDataProvider => "MySqlConnector";

        public IEnumerable<IConnectionStringSettings> ConnectionStrings { get; }

        public bool IsEmpty => authAccess.IsEmpty;
        
        public string ConnectionString => worldAccess.UseSqlite
            ? SqliteConnections.ConnectionString(worldAccess.SqliteFile)
            : $"Server={worldAccess.Host};Port={worldAccess.Port ?? 3306};Database={worldAccess.Database};Uid={worldAccess.User};Pwd={worldAccess.Password};AllowUserVariables=True;TreatTinyAsBoolean=False";

        public string AuthConnectionString => authAccess.UseSqlite
            ? SqliteConnections.ConnectionString(authAccess.SqliteFile)
            : $"Server={authAccess.Host};Port={authAccess.Port ?? 3306};Database={authAccess.Database};Uid={authAccess.User};Pwd={authAccess.Password};AllowUserVariables=True;TreatTinyAsBoolean=False";

        public string DatabaseName { get; }
    }
}