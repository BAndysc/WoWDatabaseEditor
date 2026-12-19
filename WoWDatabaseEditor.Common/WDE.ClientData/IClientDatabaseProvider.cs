namespace WDE.ClientData;

/// <summary>The client data of the configured client (DBC settings), opened on first use.</summary>
public interface IClientDatabaseProvider
{
    /// <summary>Null when no client data is configured or the folder is missing.</summary>
    ClientDatabase? Database { get; }
}
