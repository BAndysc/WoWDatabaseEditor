namespace WDE.MySqlDatabaseCommon.Providers
{
    public interface IDbAccess
    {
        public string? Host { get; set; }
        public string? Password { get; set; }
        public int? Port { get; set; }
        public string? User { get; set; }
        public string? Database { get; set; }
        
        /// <summary>The database is an SQLite file, not a schema of a MySQL server (only some cores can use one)</summary>
        public bool UseSqlite { get => false; set { } }
        public string? SqliteFile { get => null; set { } }

        public bool IsEmpty { get; }
    }
}