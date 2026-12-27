using System.Threading.Tasks;
using WDE.Common.Database;
using WDE.Common.Services.QueryParser;
using WDE.Common.Services.QueryParser.Models;
using WDE.Module.Attributes;
using WDE.QueryGenerators.Base;

namespace WDE.MapSpawns.Models.Solution;

/// <summary>Spawn groups changed by SQL, for the tables which have no table editor on the core.</summary>
[AutoRegister]
public class SpawnGroupsQueryParser : IQueryParserProvider
{
    private const string GroupColumn = "Id";

    private readonly HashSet<DatabaseTable> tables = new();
    private readonly HashSet<uint> groups = new();

    public SpawnGroupsQueryParser(IQueryGenerator<ISpawnGroupTemplate> templates,
        IQueryGenerator<ISpawnGroupSpawn> spawns,
        IQueryGenerator<ISpawnGroupFormation> formations,
        IQueryGenerator<ISpawnGroupRandomEntry> randomEntries,
        IQueryGenerator<ISpawnGroupLinkedGroup> linkedGroups,
        IQueryGenerator<ISpawnGroupSquadMember> squads)
    {
        foreach (var table in new[] { templates.TableName, spawns.TableName, formations.TableName, randomEntries.TableName, linkedGroups.TableName, squads.TableName })
            if (table != null)
                tables.Add(table.Value);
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
        if (!tables.Contains(table))
            return false;
        for (int i = 0; i < columns.Count; ++i)
        {
            if (columns[i].Equals(GroupColumn, StringComparison.OrdinalIgnoreCase) && values[i] is long group)
            {
                groups.Add((uint)group);
                return true;
            }
        }
        return false;
    }

    public void Finish(IQueryParsingContext context)
    {
        foreach (var group in groups)
            context.ProduceItem(new SpawnGroupsSolutionItem { GroupId = group });
    }
}
