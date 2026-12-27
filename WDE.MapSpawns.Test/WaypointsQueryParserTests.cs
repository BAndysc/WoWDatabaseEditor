using NSubstitute;
using NUnit.Framework;
using System.Threading.Tasks;
using WDE.Common;
using WDE.Common.CoreVersion;
using WDE.Common.Database;
using WDE.Common.Services.QueryParser;
using WDE.Common.Services.QueryParser.Models;
using WDE.MapSpawns.Models.Solution;
using WDE.MapSpawns.Models.Waypoints;
using WDE.QueryGenerators.Base;

namespace WDE.MapSpawns.Test;

public class WaypointsQueryParserTests
{
    private IQueryParsingContext context = null!;
    private WaypointsQueryParser parser = null!;

    [SetUp]
    public void SetUp()
    {
        var schema = Substitute.For<IWaypointSchemaInfoProvider>();
        schema.TableName(default).ReturnsForAnyArgs((string?)null);
        schema.PathIdColumn(default).ReturnsForAnyArgs((string?)null);
        schema.TableName(WaypointTables.WaypointData).Returns("waypoint_data");
        schema.PathIdColumn(WaypointTables.WaypointData).Returns("id");
        context = Substitute.For<IQueryParsingContext>();
        parser = new WaypointsQueryParser(new[] { schema });
    }

    [Test]
    public async Task OnePathForDeleteAndInsert()
    {
        var table = DatabaseTable.WorldTable("waypoint_data");
        Assert.That(await parser.ParseDelete(new DeleteQuery(table, new WhereCondition(new EqualityWhereCondition("id", 50L, ""))), context), Is.True);
        Assert.That(await parser.ParseInsert(new InsertQuery(table, new[] { "id", "point" }, new[] { new object[] { 50L, 1L }, new object[] { 50L, 2L } }), context), Is.True);
        parser.Finish(context);

        context.Received(1).ProduceItem(Arg.Any<ISolutionItem>());
        context.Received(1).ProduceItem(new WaypointsSolutionItem { Source = (int)WaypointSource.TrinityWaypointData, Key = 50 });
    }

    [Test]
    public async Task OtherTablesAreNotTaken()
    {
        Assert.That(await parser.ParseDelete(new DeleteQuery(DatabaseTable.WorldTable("creature"), new WhereCondition(new EqualityWhereCondition("id", 50L, ""))), context), Is.False);
    }
}
