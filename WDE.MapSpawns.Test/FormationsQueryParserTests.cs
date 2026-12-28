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

public class FormationsQueryParserTests
{
    private static readonly DatabaseTable Table = DatabaseTable.WorldTable("creature_formations");
    private IQueryParsingContext context = null!;
    private FormationsQueryParser parser = null!;

    [SetUp]
    public void SetUp()
    {
        var generator = Substitute.For<IQueryGenerator<ICreatureFormation>>();
        generator.TableName.Returns(Table);
        context = Substitute.For<IQueryParsingContext>();
        parser = new FormationsQueryParser(generator);
    }

    [TestCase("leaderGUID")]
    [TestCase("LeaderGUID")]
    public async Task OneItemPerLeader(string column)
    {
        Assert.That(await parser.ParseDelete(new DeleteQuery(Table, new WhereCondition(new EqualityWhereCondition(column, 50L, ""))), context), Is.True);
        Assert.That(await parser.ParseInsert(new InsertQuery(Table, new[] { column, "memberGUID" }, new[] { new object[] { 50L, 50L }, new object[] { 50L, 51L } }), context), Is.True);
        parser.Finish(context);

        context.Received(1).ProduceItem(Arg.Any<ISolutionItem>());
        context.Received(1).ProduceItem(new FormationsSolutionItem { LeaderGuid = 50 });
    }

    [Test]
    public async Task OtherTablesAreNotTaken() =>
        Assert.That(await parser.ParseDelete(new DeleteQuery(DatabaseTable.WorldTable("creature"), new WhereCondition(new EqualityWhereCondition("leaderGUID", 50L, ""))), context), Is.False);
}
