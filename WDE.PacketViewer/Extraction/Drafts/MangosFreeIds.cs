using System;
using System.Threading.Tasks;
using WDE.Common.Database;
using WDE.Common.Services.Mcp;
using WDE.PacketViewer.Extraction.Drafts.Models;

namespace WDE.PacketViewer.Extraction.Drafts;

/// <summary>Finds ids for new relays and paths.</summary>
internal sealed class MangosFreeIds(IMySqlExecutor executor, IMcpToolCaller tools)
{
    /// <summary>The scripts and the paths of a creature have ids from its entry * 100</summary>
    private const int IdsOfCreature = 100;

    /// <summary>Where the ids of a creature begin.</summary>
    public static long FirstOf(uint entry) => (long)entry * IdsOfCreature;

    public async Task<long> FindRelay(uint entry, long from = 0)
    {
        var relay = Math.Max(from, FirstOf(entry));
        while (true)
        {
            relay = await Find(DbScriptTable.Relay, relay);
            // the scene drafted before can be open in the editor, not saved yet
            if (!await IsOpenRelay(relay))
                return relay;
            relay++;
        }
    }

    public Task<long> FindPath(uint entry, long from = 0) =>
        Find(MangosWaypointRow.Table, nameof(MangosWaypointRow.PathId), Math.Max(from, FirstOf(entry)));

    /// <returns>the first free id from the given one</returns>
    public Task<long> Find(DbScriptTable table, long from) => Find(table.TableName(), "id", from);

    private async Task<long> Find(string table, string column, long free)
    {
        var rows = await executor.ExecuteSelectSql(
            $"SELECT DISTINCT `{column}` FROM `{table}` WHERE `{column}` BETWEEN {free} AND {free + IdsOfCreature - 1} ORDER BY `{column}`");
        foreach (var row in rows)
            if (Convert.ToInt64(rows.Value(row, 0)) == free)
                free++;
        return free;
    }

    private async Task<bool> IsOpenRelay(long relay)
    {
        if (!tools.Has(ScriptTools.DbScriptGet))
            return false;
        try
        {
            return DraftJson.Read<DbScriptContent>(await tools.Call(ScriptTools.DbScriptGet, new DbScriptReference(DbScriptTable.Relay, relay))).Rows is { Count: > 0 };
        }
        catch (McpNotFoundException) // there is no such script
        {
            return false;
        }
    }
}
