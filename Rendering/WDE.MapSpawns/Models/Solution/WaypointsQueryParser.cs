using WDE.Common.Database;
using WDE.Common.Services.QueryParser;
using WDE.MapSpawns.Models.Waypoints;
using WDE.Module.Attributes;
using WDE.QueryGenerators.Base;

namespace WDE.MapSpawns.Models.Solution;

/// <summary>Paths changed by SQL, for the waypoint tables which have no table editor on the core.</summary>
[AutoRegister]
public class WaypointsQueryParser : KeyColumnQueryParser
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

    protected override string? KeyColumnOf(DatabaseTable table) => tables.TryGetValue(table, out var path) ? path.column : null;

    protected override void Add(DatabaseTable table, uint key) => paths.Add(new WaypointsSolutionItem { Source = (int)tables[table].source, Key = key });

    public override void Finish(IQueryParsingContext context)
    {
        foreach (var path in paths)
            context.ProduceItem(path);
    }
}
