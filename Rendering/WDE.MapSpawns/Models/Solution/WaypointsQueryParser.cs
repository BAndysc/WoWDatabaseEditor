using System.Threading.Tasks;
using WDE.Common.Database;
using WDE.Common.Services.QueryParser;
using WDE.Common.Services.QueryParser.Models;
using WDE.MapSpawns.Models.Waypoints;
using WDE.Module.Attributes;
using WDE.QueryGenerators.Base;

namespace WDE.MapSpawns.Models.Solution;

/// <summary>Paths changed by SQL, for the waypoint tables which have no table editor on the core.</summary>
[AutoRegister]
public class WaypointsQueryParser : IQueryParserProvider
{
    private readonly Dictionary<DatabaseTable, (WaypointSource source, string column)> tables = new();
    private readonly HashSet<WaypointsSolutionItem> paths = new();

    public WaypointsQueryParser(IEnumerable<IWaypointSchemaInfoProvider> schemaInfoProviders)
    {
        if (schemaInfoProviders.FirstOrDefault() is not { } schema)
            return;
        foreach (var source in WaypointSources.All)
        {
            // needs the second part of the key: every core which has it has a table editor for it
            if (source != WaypointSource.MangosCreatureMovementTemplate &&
                schema.TableName(source.ToFlag()) is { } table && schema.PathIdColumn(source.ToFlag()) is { } column)
                tables[DatabaseTable.WorldTable(table)] = (source, column);
        }
    }

    public bool IsFallback => true;

    public Task<bool> ParseDelete(DeleteQuery query, IQueryParsingContext context) =>
        Task.FromResult(query.Where.Conditions.All(c => Add(query.TableName, c.Columns, c.Values)));

    public Task<bool> ParseUpdate(UpdateQuery query, IQueryParsingContext context) =>
        Task.FromResult(query.Where.Conditions.All(c => Add(query.TableName, c.Columns, c.Values)));

    public Task<bool> ParseInsert(InsertQuery query, IQueryParsingContext context) =>
        Task.FromResult(query.Inserts.All(row => Add(query.TableName, query.Columns, row)));

    private bool Add(DatabaseTable table, IReadOnlyList<string> columns, IReadOnlyList<object?> values)
    {
        if (!tables.TryGetValue(table, out var path))
            return false;
        for (int i = 0; i < columns.Count; ++i)
        {
            if (columns[i].Equals(path.column, StringComparison.OrdinalIgnoreCase) && values[i] is long key)
            {
                paths.Add(new WaypointsSolutionItem { Source = (int)path.source, Key = (uint)key });
                return true;
            }
        }
        return false;
    }

    public void Finish(IQueryParsingContext context)
    {
        foreach (var path in paths)
            context.ProduceItem(path);
    }
}
