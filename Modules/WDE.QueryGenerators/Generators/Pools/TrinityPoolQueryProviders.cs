using WDE.Common.Database;
using WDE.Module.Attributes;
using WDE.QueryGenerators.Base;
using WDE.SqlQueryGenerator;

namespace WDE.QueryGenerators.Generators.Pools;

/// <summary>The rows of one type in Trinity's `pool_members`.</summary>
internal abstract class TrinityPoolMemberQueryProvider<T>(PoolMemberType type) : BaseInsertQueryProvider<T>,
    IDeleteQueryProvider<T>, IDeleteAllQueryProvider<T>
{
    private readonly int type = (int)type;

    public override DatabaseTable TableName => DatabaseTable.WorldTable("pool_members");

    protected abstract uint MemberOf(T row);
    protected abstract uint PoolOf(T row);

    public IQuery Delete(T row)
    {
        var member = MemberOf(row);
        return Queries.Table(TableName)
            .Where(r => r.Column<int>("type") == type && r.Column<uint>("spawnId") == member)
            .Delete();
    }

    public virtual IQuery DeleteAll(T row)
    {
        var pool = PoolOf(row);
        return Queries.Table(TableName)
            .Where(r => r.Column<int>("type") == type && r.Column<uint>("poolSpawnId") == pool)
            .Delete();
    }

    protected object ToRow(T row, float chance, string? description) => new
    {
        type,
        spawnId = MemberOf(row),
        poolSpawnId = PoolOf(row),
        chance,
        description
    };
}

[AutoRegister]
[RequiresCore("TrinityWrath", "TrinityCata", "TrinityMaster")]
internal class TrinityPoolCreatureQueryProvider() : TrinityPoolMemberQueryProvider<IPoolCreatureMember>(PoolMemberType.Creature)
{
    protected override uint MemberOf(IPoolCreatureMember row) => row.Guid;
    protected override uint PoolOf(IPoolCreatureMember row) => row.PoolEntry;
    protected override object Convert(IPoolCreatureMember row) => ToRow(row, row.Chance, row.Description);
}

[AutoRegister]
[RequiresCore("TrinityWrath", "TrinityCata", "TrinityMaster")]
internal class TrinityPoolGameObjectQueryProvider() : TrinityPoolMemberQueryProvider<IPoolGameObjectMember>(PoolMemberType.GameObject)
{
    protected override uint MemberOf(IPoolGameObjectMember row) => row.Guid;
    protected override uint PoolOf(IPoolGameObjectMember row) => row.PoolEntry;
    protected override object Convert(IPoolGameObjectMember row) => ToRow(row, row.Chance, row.Description);
}

[AutoRegister]
[RequiresCore("TrinityWrath", "TrinityCata", "TrinityMaster")]
internal class TrinityPoolNestingQueryProvider() : TrinityPoolMemberQueryProvider<IPoolNesting>(PoolMemberType.Pool)
{
    protected override uint MemberOf(IPoolNesting row) => row.PoolId;
    protected override uint PoolOf(IPoolNesting row) => row.MotherPool;
    protected override object Convert(IPoolNesting row) => ToRow(row, row.Chance, row.Description);

    /// <summary>In both directions: the link to its mother, and those of its children.</summary>
    public override IQuery DeleteAll(IPoolNesting row) => Queries.Table(TableName)
        .Where(r => r.Column<int>("type") == (int)PoolMemberType.Pool &&
                    (r.Column<uint>("spawnId") == row.PoolId || r.Column<uint>("poolSpawnId") == row.PoolId))
        .Delete();
}
