using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using WDE.Common.Database;
using WDE.Common.Services.Mcp;
using WDE.PacketViewer.Extraction.Drafts.Models;
using WDE.PacketViewer.Extraction.Verification;

namespace WDE.PacketViewer.Extraction.Drafts;

/// <summary>Finds ids for new relays and paths, also none of the drafts which aren't in the database yet.</summary>
internal sealed class MangosFreeIds(IMySqlExecutor executor, IMcpToolCaller tools, ScriptDrafts? drafted = null)
{
    /// <summary>The scripts and the paths of a creature have ids from its entry * 100</summary>
    private const int IdsOfCreature = 100;

    /// <summary>Where the ids of a creature begin.</summary>
    public static long FirstOf(uint entry) => (long)entry * IdsOfCreature;

    /// <summary>The ids of these drafts aren't free either.</summary>
    public MangosFreeIds Without(IReadOnlyList<SniffScriptDraft> drafts) => new(executor, tools, ScriptDrafts.Of(drafts));

    public Task<long> FindRelay(uint entry, long from = 0) => FindScript(DbScriptTable.Relay, entry, from);

    /// <summary>Of a script which a point of a path starts.</summary>
    public Task<long> FindMovementScript(uint entry, long from = 0) => FindScript(DbScriptTable.CreatureMovement, entry, from);

    private async Task<long> FindScript(DbScriptTable table, uint entry, long from)
    {
        var script = Math.Max(from, FirstOf(entry));
        while (true)
        {
            script = await Find(table, script);
            // the scene drafted before can be open in the editor, not saved yet
            if (!await IsOpen(new DbScriptReference(table, script)))
                return script;
            script++;
        }
    }

    public Task<long> FindPath(uint entry, long from = 0) =>
        Find(MangosWaypointRow.Table, nameof(MangosWaypointRow.PathId), Math.Max(from, FirstOf(entry)));

    /// <summary>Of dbscript_random_templates.</summary>
    public Task<long> FindTemplate(long from) => Find(MangosRandomTemplateRow.Table, MangosRandomTemplateRow.IdColumn, from);

    /// <returns>the first free id from the given one</returns>
    public Task<long> Find(DbScriptTable table, long from) => Find(table.TableName(), "id", from);

    private async Task<long> Find(string table, string column, long from)
    {
        var free = await FindInDatabase(table, column, from);
        while (IdsOfDrafts(table).Contains(free))
            free = await FindInDatabase(table, column, free + 1);
        return free;
    }

    private IEnumerable<long> IdsOfDrafts(string table) => drafted == null ? [] : table switch
    {
        MangosWaypointRow.Table => drafted.RowsOf<MangosWaypointRow>(table).Select(row => row.PathId),
        MangosRandomTemplateRow.Table => drafted.RowsOf<MangosRandomTemplateRow>(table).Select(row => row.Id),
        _ => drafted.Of<DbScriptDraft>(ScriptTools.DbScriptUpdate).Where(script => script.Type.TableName() == table).Select(script => script.Id)
    };

    private async Task<long> FindInDatabase(string table, string column, long free)
    {
        var rows = await executor.ExecuteSelectSql(
            $"SELECT DISTINCT `{column}` FROM `{table}` WHERE `{column}` BETWEEN {free} AND {free + IdsOfCreature - 1} ORDER BY `{column}`");
        foreach (var row in rows)
            if (Convert.ToInt64(rows.Value(row, 0)) == free)
                free++;
        return free;
    }

    private async Task<bool> IsOpen(DbScriptReference script)
    {
        if (!tools.Has(ScriptTools.DbScriptGet))
            return false;
        try
        {
            return DraftJson.Read<DbScriptContent>(await tools.Call(ScriptTools.DbScriptGet, script)).Rows is { Count: > 0 };
        }
        catch (McpNotFoundException) // there is no such script
        {
            return false;
        }
    }
}
