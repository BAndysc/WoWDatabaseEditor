using System.Threading.Tasks;
using WDE.Common.Database;
using WDE.Common.Services.QueryParser;
using WDE.Common.Services.QueryParser.Models;
using WDE.Module.Attributes;
using WDE.QueryGenerators.Base;

namespace WDE.MapSpawns.Models.Solution;

/// <summary>Pools of spawns changed by SQL, for the tables which have no table editor on the core.</summary>
[AutoRegister]
public class PoolsQueryParser(IQueryGenerator<IPoolTemplate> templates, IEnumerable<IPoolSchemaInfoProvider> schemas) : IQueryParserProvider
{
    private const string TemplateKey = "entry";

    private readonly record struct Member(PoolMemberType Type, uint Id);

    private readonly DatabaseTable? templateTable = templates.TableName;
    private readonly IPoolSchemaInfoProvider? schema = schemas.FirstOrDefault();
    private readonly HashSet<uint> pools = new();
    /// <summary>Taken out of a pool the SQL does not name.</summary>
    private readonly HashSet<Member> removed = new();

    public bool IsFallback => true;

    public Task<bool> ParseDelete(DeleteQuery query, IQueryParsingContext context) => Task.FromResult(TryAdd(query.TableName, query.Where));

    public Task<bool> ParseUpdate(UpdateQuery query, IQueryParsingContext context) => Task.FromResult(TryAdd(query.TableName, query.Where));

    public Task<bool> ParseInsert(InsertQuery query, IQueryParsingContext context) =>
        Task.FromResult(query.Inserts.All(row => TryAdd(query.TableName, query.Columns, row)));

    public void Finish(IQueryParsingContext context)
    {
        foreach (var pool in pools)
            context.ProduceItem(new PoolsSolutionItem { PoolId = pool });
        foreach (var member in removed)
            context.AddError($"The {NameOf(member.Type)} {member.Id} is taken out of a pool which the query does not name: the pool is not added to the session.");
    }

    private static string NameOf(PoolMemberType type) => type switch
    {
        PoolMemberType.Creature => "creature",
        PoolMemberType.GameObject => "gameobject",
        _ => "pool"
    };

    private bool TryAdd(DatabaseTable table, WhereCondition where) =>
        where.Conditions.All(c => TryAdd(table, c.Columns, c.Values));

    private bool TryAdd(DatabaseTable table, IReadOnlyList<string> columns, IReadOnlyList<object?> values)
    {
        if (table == templateTable)
            return Find(columns, values, TemplateKey) is { } template && Add(template);
        if (table.Database != DataDatabaseType.World || schema?.MemberColumnsOf(table.Table) is not { } names)
            return false;

        var member = Find(columns, values, names.Member);
        // the item of a pool has its place in its mother as well, the mother has not changed then
        if (names.Type == PoolMemberType.Pool && member is { } child)
            return Add(child);
        if (Find(columns, values, names.Pool) is { } pool)
        {
            if (member is { } known)
                removed.Remove(new Member(names.Type, known));
            return Add(pool);
        }
        if (member is not { } id)
            return false;
        removed.Add(new Member(names.Type, id));
        return true;
    }

    private bool Add(uint pool)
    {
        pools.Add(pool);
        return true;
    }

    private static uint? Find(IReadOnlyList<string> columns, IReadOnlyList<object?> values, string column)
    {
        for (int i = 0; i < columns.Count; ++i)
            if (columns[i].Equals(column, StringComparison.OrdinalIgnoreCase) && values[i] is long value)
                return (uint)value;
        return null;
    }
}
