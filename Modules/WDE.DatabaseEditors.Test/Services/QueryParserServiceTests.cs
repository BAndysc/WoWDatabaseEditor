using System.Collections.Generic;
using System.Threading.Tasks;
using NSubstitute;
using NSubstitute.Core;
using NUnit.Framework;
using WDE.Common.Database;
using WDE.Common.Services;
using WDE.Common.Services.QueryParser;
using WDE.Common.Sessions;
using WDE.DatabaseEditors.Data.Interfaces;
using WDE.DatabaseEditors.Data.Structs;
using WDE.DatabaseEditors.Loaders;
using WDE.DatabaseEditors.Models;
using WDE.DatabaseEditors.Services;
using WDE.DatabaseEditors.Solution;
using WDE.SqlInterpreter;

namespace WDE.DatabaseEditors.Test.Services;

public class QueryParserServiceTests
{
    private IQueryParserService parserService = null!;
    private IDatabaseTableDataProvider dataLoader = null!;

    [SetUp]
    public void Setup()
    {
        var tableDefinitionProvider = Substitute.For<ITableDefinitionProvider>();
        var sessionService = Substitute.For<ISessionService>();
        dataLoader = Substitute.For<IDatabaseTableDataProvider>();

        var definition = new DatabaseTableDefinitionJson()
        {
            DataDatabaseType = DataDatabaseType.Hotfix,
            TableName = "table",
            RecordMode = RecordMode.SingleRow,
            PrimaryKey = new List<ColumnFullName>() { new ColumnFullName(null,  "spawnId"), new ColumnFullName(null, "spawnType") },
            Groups = new List<DatabaseColumnsGroupJson>()
            {
                new DatabaseColumnsGroupJson()
                {
                    Fields = new List<DatabaseColumnJson>()
                    {
                        new()
                        {
                            DbColumnName = "spawnType"
                        },
                        new()
                        {
                            DbColumnName = "spawnId"
                        },
                        new()
                        {
                            DbColumnName = "a"
                        },
                        new()
                        {
                            DbColumnName = "b"
                        },
                        new()
                        {
                            DbColumnName = "c"
                        },
                    }
                }
            }
        };

        dataLoader.Load(default!, default, default, default, default)
            .ReturnsForAnyArgs(
                Task.FromResult<IDatabaseTableData?>(new DatabaseTableData(definition, new List<DatabaseEntity>()
                {
                    new DatabaseEntity(true, new DatabaseKey(0, 18675), new Dictionary<ColumnFullName, IDatabaseField>(), null)
                })));

        tableDefinitionProvider
            .GetDefinitionByTableName(DatabaseTable.HotfixTable("table"))
            .Returns(definition);


        var evaluator = new BaseQueryEvaluator("world", null, DataDatabaseType.Hotfix);
        parserService = new QueryParserService(
            evaluator,
            () => new QueryParserService.Context(evaluator, new []{new GenericTableQueryParserProvider(tableDefinitionProvider, dataLoader, sessionService)})
        );
    }

    [Test]
    public async Task TestInsertRow()
    {
        var result = await parserService.GenerateItemsForQuery(
            "INSERT IGNORE INTO `table` (`spawnType`, `spawnId`, `a`, `b`, `c`) VALUES (0, 18675, 1, 8, 0)");
        Assert.AreEqual(0, result.errors.Count);
        Assert.AreEqual(1, result.items.Count);
        var item = (DatabaseTableSolutionItem)result.items[0];
        Assert.AreEqual(DatabaseTable.HotfixTable("table"), item.TableName);
        Assert.AreEqual(1, item.Entries.Count);
        Assert.AreEqual(new DatabaseKey(18675, 0), item.Entries[0].Key);
        Assert.AreEqual(false, item.Entries[0].ExistsInDatabase);
    }

    [Test]
    public async Task TestInsertRowDifferentOrderDoesntMatter()
    {
        var result = await parserService.GenerateItemsForQuery(
            "INSERT IGNORE INTO `table` (`spawnId`, `spawnType`, `a`, `b`, `c`) VALUES (18675, 0, 1, 8, 0)");
        Assert.AreEqual(0, result.errors.Count);
        Assert.AreEqual(1, result.items.Count);
        var item = (DatabaseTableSolutionItem)result.items[0];
        Assert.AreEqual(DatabaseTable.HotfixTable("table"), item.TableName);
        Assert.AreEqual(1, item.Entries.Count);
        Assert.AreEqual(new DatabaseKey(18675, 0), item.Entries[0].Key);
        Assert.AreEqual(false, item.Entries[0].ExistsInDatabase);
    }

    [Test]
    public async Task TestInsertTwoRows()
    {
        var result = await parserService.GenerateItemsForQuery(
            "INSERT IGNORE INTO `table` (`spawnType`, `spawnId`, `a`, `b`, `c`) VALUES (0, 18675, 1, 8, 0), (1, 18675, 1, 8, 0)");
        Assert.AreEqual(0, result.errors.Count);
        Assert.AreEqual(1, result.items.Count);
        var item = (DatabaseTableSolutionItem)result.items[0];
        Assert.AreEqual(DatabaseTable.HotfixTable("table"), item.TableName);
        Assert.AreEqual(2, item.Entries.Count);
        Assert.AreEqual(new DatabaseKey(18675, 0), item.Entries[0].Key);
        Assert.AreEqual(new DatabaseKey(18675, 1), item.Entries[1].Key);
        Assert.AreEqual(false, item.Entries[0].ExistsInDatabase);
        Assert.AreEqual(false, item.Entries[1].ExistsInDatabase);
    }

    /// <summary>Tables which are joined can have a column with the same name.</summary>
    [Test]
    public async Task TestRowsOfAConditionAreFoundWithTheNameOfTheTable()
    {
        await parserService.GenerateItemsForQuery("UPDATE `table` SET `a` = 1 WHERE `b` = 5 AND `c` = 2;");
        await dataLoader.Received().Load(DatabaseTable.HotfixTable("table"), "`table`.`b` = 5 AND `table`.`c` = 2", 0, Arg.Any<int?>(), null);
    }

    [Test]
    public async Task TestDelete()
    {
        var result = await parserService.GenerateItemsForQuery(
            "DELETE FROM `table` WHERE `spawnType` = 0 AND `spawnId` = 18675;");
        Assert.AreEqual(0, result.errors.Count);
        Assert.AreEqual(1, result.items.Count);
        var item = (DatabaseTableSolutionItem)result.items[0];
        Assert.AreEqual(DatabaseTable.HotfixTable("table"), item.TableName);
        Assert.AreEqual(0, item.Entries.Count);
        Assert.AreEqual(new DatabaseKey(18675, 0), item.DeletedEntries[0]);
    }
    
    [Test]
    public async Task TestDeleteThenInsert()
    {
        var result = await parserService.GenerateItemsForQuery(
            "DELETE FROM `table` WHERE `spawnType` = 0 AND `spawnId` = 18675; INSERT IGNORE INTO `table` (`spawnType`, `spawnId`, `a`, `b`, `c`) VALUES (0, 18675, 1, 8, 0);");
        Assert.AreEqual(0, result.errors.Count);
        Assert.AreEqual(1, result.items.Count);
        var item = (DatabaseTableSolutionItem)result.items[0];
        Assert.AreEqual(DatabaseTable.HotfixTable("table"), item.TableName);
        Assert.AreEqual(0, item.DeletedEntries.Count);
        Assert.AreEqual(1, item.Entries.Count);
        Assert.AreEqual(new DatabaseKey(18675, 0), item.Entries[0].Key);
        Assert.AreEqual(false, item.Entries[0].ExistsInDatabase);
    }

    private static readonly DatabaseTable GossipOptions = DatabaseTable.WorldTable("gossip_menu_option");

    private static IQueryParserService CreateGossipParser(params long[] existingOptions)
    {
        var menu = new ColumnFullName(null, "MenuID");
        var option = new ColumnFullName(null, "OptionID");
        var definition = new DatabaseTableDefinitionJson()
        {
            TableName = "gossip_menu_option",
            RecordMode = RecordMode.MultiRecord,
            TablePrimaryKeyColumnName = menu,
            PrimaryKey = new List<ColumnFullName>() { menu, option },
            Condition = new DatabaseConditionReferenceJson()
            {
                SourceType = 15,
                SourceGroupColumn = new DatabaseConditionColumn() { Name = menu },
                SourceEntryColumn = option
            }
        };
        var rows = new List<DatabaseEntity>();
        foreach (var id in existingOptions)
            rows.Add(new DatabaseEntity(true, new DatabaseKey(11635), new Dictionary<ColumnFullName, IDatabaseField>()
            {
                { menu, new DatabaseField<long>(menu, new ValueHolder<long>(11635, false)) },
                { option, new DatabaseField<long>(option, new ValueHolder<long>(id, false)) }
            }, null));

        var definitions = Substitute.For<ITableDefinitionProvider>();
        definitions.Definitions.Returns(new[] { definition });
        definitions.GetDefinitionByTableName(GossipOptions).Returns(definition);
        var loader = Substitute.For<IDatabaseTableDataProvider>();
        loader.Load(default!, default, default, default, default)
            .ReturnsForAnyArgs(Task.FromResult<IDatabaseTableData?>(new DatabaseTableData(definition, rows)));
        var evaluator = new BaseQueryEvaluator("world", null, DataDatabaseType.World);
        return new QueryParserService(evaluator, () => new QueryParserService.Context(evaluator,
            new[] { new GenericTableQueryParserProvider(definitions, loader, Substitute.For<ISessionService>()) }));
    }

    private const string GossipConditionsSql =
        "DELETE FROM `conditions` WHERE `SourceTypeOrReferenceId` = 15 AND `SourceGroup` = 11635 AND `SourceEntry` = 1;\n" +
        "INSERT INTO `conditions` (`SourceTypeOrReferenceId`, `SourceGroup`, `SourceEntry`, `SourceId`, `ConditionTypeOrReference`) VALUES (15, 11635, 1, 0, 47);";

    [Test]
    public async Task TestConditionsBelongToTheItemOfTheirRow()
    {
        var result = await CreateGossipParser(0, 1).GenerateItemsForQuery(GossipConditionsSql);
        Assert.AreEqual(0, result.errors.Count);
        Assert.AreEqual(2, result.items.Count);
        foreach (DatabaseTableSolutionItem item in result.items)
        {
            Assert.AreEqual(GossipOptions, item.TableName);
            Assert.AreEqual(new DatabaseKey(11635), item.Entries[0].Key);
        }
    }

    [Test]
    public async Task TestConditionsWithoutTheirRowAreNotLost()
    {
        var result = await CreateGossipParser(0).GenerateItemsForQuery(GossipConditionsSql);
        Assert.AreEqual(1, result.errors.Count);
        Assert.AreEqual(0, result.items.Count);
    }

    [Test]
    public async Task TestConditionsDeletedWithTheFirstInsertOfTheirRow()
    {
        var result = await CreateGossipParser().GenerateItemsForQuery(
            "DELETE FROM `gossip_menu_option` WHERE `MenuID` = 11635;\n" +
            "INSERT INTO `gossip_menu_option` (`MenuID`, `OptionID`) VALUES (11635, 1);\n" +
            "DELETE FROM `conditions` WHERE `SourceTypeOrReferenceId` = 15 AND `SourceGroup` IN (11635);");
        Assert.AreEqual(0, result.errors.Count);
        Assert.IsTrue(result.items.Count > 0);
    }
}
