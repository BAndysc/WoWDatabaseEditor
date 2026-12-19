using System;
using System.IO;
using DBCD.Providers;
using WDE.ClientData;
using WDE.DbcStore.Data;
using WDE.Module.Attributes;

namespace WDE.DbcStore.Providers;

/// <summary>
/// The on-demand client data (<see cref="ClientDatabase"/>) of the folder + version set in the DBC settings,
/// with definitions from the editor's WoWDBDefs cache. Opened on first use; DBC settings changes need a restart
/// anyway, so it is never reopened.
/// </summary>
[AutoRegister]
[SingleInstance]
public class ClientDatabaseProvider : IClientDatabaseProvider, IDisposable
{
    private readonly IDbcSettingsProvider settingsProvider;
    private readonly IDBDProvider dbdProvider;
    private readonly object sync = new();
    private bool opened;
    private ClientDatabase? database;

    public ClientDatabaseProvider(IDbcSettingsProvider settingsProvider, IDBDProvider dbdProvider)
    {
        this.settingsProvider = settingsProvider;
        this.dbdProvider = dbdProvider;
    }

    public ClientDatabase? Database
    {
        get
        {
            lock (sync)
            {
                if (opened)
                    return database;
                opened = true;
                var settings = settingsProvider.GetSettings();
                if (settings.SkipLoading || string.IsNullOrEmpty(settings.Path) || !Directory.Exists(settings.Path))
                    return null;
                database = new ClientDatabase(settings.Path, new DbdSource(dbdProvider), BuildOf(settings.DBCVersion), (int)settings.DBCLocale);
                return database;
            }
        }
    }

    /// <summary>The build WDBC / WDB2 definitions are picked by (WDC files carry a layout hash instead).</summary>
    private static string? BuildOf(DBCVersions version) => version switch
    {
        DBCVersions.TBC_8606 => "2.4.3.8606",
        DBCVersions.WOTLK_12340 => "3.3.5.12340",
        DBCVersions.CATA_15595 => "4.3.4.15595",
        DBCVersions.MOP_18414 => "5.4.8.18414",
        DBCVersions.LEGION_26972 => "7.3.5.26972",
        _ => null
    };

    private sealed class DbdSource : IDbdSource
    {
        private readonly IDBDProvider provider;
        public DbdSource(IDBDProvider provider) => this.provider = provider;
        public Stream? Open(string tableName) => provider.StreamForTableName(tableName, null);
    }

    public void Dispose()
    {
        lock (sync)
            database?.Dispose();
    }
}
