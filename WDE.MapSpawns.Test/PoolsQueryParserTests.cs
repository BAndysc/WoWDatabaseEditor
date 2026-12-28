using System.Linq;
using System.Threading.Tasks;
using NSubstitute;
using NUnit.Framework;
using WDE.Common;
using WDE.Common.Database;
using WDE.Common.Services.QueryParser;
using WDE.Common.Services.QueryParser.Models;
using WDE.MapSpawns.Models.Solution;
using WDE.QueryGenerators.Base;

namespace WDE.MapSpawns.Test;

public class PoolsQueryParserTests
{
    private static readonly DatabaseTable Templates = DatabaseTable.WorldTable("templates");
    private static readonly DatabaseTable GameObjects = DatabaseTable.WorldTable("gameobjects");
    private static readonly DatabaseTable Nestings = DatabaseTable.WorldTable("nestings");
    private IQueryParsingContext context = null!;
    private PoolsQueryParser parser = null!;

    [SetUp]
    public void SetUp()
    {
        var templates = Substitute.For<IQueryGenerator<IPoolTemplate>>();
        templates.TableName.Returns(Templates);
        var schema = Substitute.For<IPoolSchemaInfoProvider>();
        schema.MemberColumnsOf(GameObjects.Table).Returns(new PoolMemberColumns(PoolMemberType.GameObject, "pool", "spawn"));
        schema.MemberColumnsOf(Nestings.Table).Returns(new PoolMemberColumns(PoolMemberType.Pool, "mother", "child"));
        context = Substitute.For<IQueryParsingContext>();
        parser = new PoolsQueryParser(templates, new[] { schema });
    }

    private Task<bool> Delete(DatabaseTable table, params (string column, long value)[] key) => parser.ParseDelete(new DeleteQuery(table,
        new WhereCondition(new EqualityWhereCondition(key.Select(k => k.column).ToArray(), key.Select(k => (object?)k.value).ToArray(), ""))), context);

    private Task<bool> Insert(DatabaseTable table, params (string column, long value)[] row) =>
        parser.ParseInsert(new InsertQuery(table, row.Select(r => r.column).ToArray(), new[] { row.Select(r => (object)r.value).ToArray() }), context);

    private void OnlyPools(params uint[] pools)
    {
        parser.Finish(context);
        context.Received(pools.Length).ProduceItem(Arg.Any<ISolutionItem>());
        foreach (var pool in pools)
            context.Received(1).ProduceItem(new PoolsSolutionItem { PoolId = pool });
    }

    [Test]
    public async Task SpawnMovedToAPool_IsThePool()
    {
        Assert.That(await Delete(GameObjects, ("spawn", 100)), Is.True);
        Assert.That(await Insert(GameObjects, ("spawn", 100), ("pool", 7)), Is.True);

        OnlyPools(7);
        context.DidNotReceiveWithAnyArgs().AddError(default!);
    }

    [Test]
    public async Task SpawnTakenOut_CannotBeFound()
    {
        Assert.That(await Delete(GameObjects, ("spawn", 100)), Is.True);

        OnlyPools();
        context.Received(1).AddError(Arg.Is<string>(e => e.Contains("gameobject 100")));
    }

    [Test]
    public async Task NewPoolInAMother_LeavesTheMotherAlone()
    {
        Assert.That(await Delete(Templates, ("entry", 8)), Is.True);
        Assert.That(await Insert(Templates, ("entry", 8), ("max_limit", 1)), Is.True);
        Assert.That(await Insert(Nestings, ("child", 8), ("mother", 2)), Is.True);

        OnlyPools(8);
    }

    [Test]
    public async Task OtherTablesAreNotTaken() => Assert.That(await Delete(DatabaseTable.WorldTable("creature"), ("spawn", 1)), Is.False);
}
