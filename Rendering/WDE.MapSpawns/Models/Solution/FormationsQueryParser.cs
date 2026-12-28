using WDE.Common.Database;
using WDE.Common.Services.QueryParser;
using WDE.Module.Attributes;
using WDE.QueryGenerators.Base;

namespace WDE.MapSpawns.Models.Solution;

/// <summary>Formations changed by SQL.</summary>
[AutoRegister]
public class FormationsQueryParser(IQueryGenerator<ICreatureFormation> formations) : KeyColumnQueryParser
{
    /// <summary>The cores write it with different letter cases.</summary>
    private const string LeaderColumn = "leaderGUID";

    private readonly DatabaseTable? table = formations.TableName;
    private readonly HashSet<uint> leaders = new();

    protected override string? KeyColumnOf(DatabaseTable queried) => queried == table ? LeaderColumn : null;

    protected override void Add(DatabaseTable queried, uint leader) => leaders.Add(leader);

    public override void Finish(IQueryParsingContext context)
    {
        foreach (var leader in leaders)
            context.ProduceItem(new FormationsSolutionItem { LeaderGuid = leader });
    }
}
