using WDE.Common.Database;
using WDE.Common.Services.QueryParser;
using WDE.Module.Attributes;
using WDE.QueryGenerators.Base;

namespace WDE.MapSpawns.Models.Solution;

/// <summary>Spawn groups changed by SQL, for the tables which have no table editor on the core.</summary>
[AutoRegister]
public class SpawnGroupsQueryParser : KeyColumnQueryParser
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

    protected override string? KeyColumnOf(DatabaseTable table) => tables.Contains(table) ? GroupColumn : null;

    protected override void Add(DatabaseTable table, uint group) => groups.Add(group);

    public override void Finish(IQueryParsingContext context)
    {
        foreach (var group in groups)
            context.ProduceItem(new SpawnGroupsSolutionItem { GroupId = group });
    }
}
