using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.Data.Sqlite;
using NSubstitute;
using NUnit.Framework;
using Prism.Events;
using WDE.CMMySqlDatabase.Data;
using WDE.CMMySqlDatabase.Sqlite;
using WDE.Common.Database;
using WDE.Common.Tasks;
using WDE.MySqlDatabaseCommon.Providers;
using WDE.MySqlDatabaseCommon.Services;
using WDE.SqlInterpreter;
using WDE.SqlQueryGenerator;

namespace WDE.CMMySqlDatabase.Test;

public class SqliteExecutorTests
{
    private string file = null!;
    private SqliteExecutor executor = null!;

    [SetUp]
    public void Setup()
    {
        file = Path.Combine(TestContext.CurrentContext.WorkDirectory, Guid.NewGuid() + ".sqlite");
        using (var connection = new SqliteConnection($"Data Source={file};Pooling=False"))
        {
            connection.Open();
            using var command = connection.CreateCommand();
            // what the conversion from MySQL gives
            command.CommandText = """
                CREATE TABLE `creature` (`guid` integer NOT NULL PRIMARY KEY AUTOINCREMENT, `id` integer NOT NULL DEFAULT '7', `x` decimal(40,20) NOT NULL DEFAULT '0.5', `name` char(100) DEFAULT NULL);
                CREATE TABLE `gossip` (`menu` integer NOT NULL, `condition_id` integer NOT NULL DEFAULT '0', PRIMARY KEY (`menu`));
                """;
            command.ExecuteNonQuery();
        }
        executor = CreateExecutor(file);
    }

    [TearDown]
    public void TearDown()
    {
        SqliteConnection.ClearAllPools();
        File.Delete(file);
    }

    private static SqliteExecutor CreateExecutor(string path)
    {
        var settings = Substitute.For<IWorldDatabaseSettingsProvider>();
        settings.Settings.Returns(new DbAccess { UseSqlite = true, SqliteFile = path });
        var database = Substitute.For<IDatabaseProvider>();
        database.IsConnected.Returns(true);
        var evaluator = Substitute.For<IQueryEvaluator>();
        return new SqliteExecutor(settings, database, evaluator, new EventAggregator(), Substitute.For<IMainThread>(), new DatabaseLogger());
    }

    private async Task<long> Count(string where = "1") =>
        (await executor.ExecuteSelectSql($"SELECT COUNT(*) FROM `creature` WHERE {where}")).Value<long>(0, 0);

    [Test]
    public async Task GeneratedQueryWithVariablesAndTexts()
    {
        const string name = "Kel'Thuzad \"\\\" \n;-- żółw";
        var query = Queries.BeginTransaction(DataDatabaseType.World);
        query.DefineVariable("GUID", 100);
        var table = query.Table(DatabaseTable.WorldTable("creature"));
        table.Insert(new { guid = query.Variable("GUID"), id = 5u, x = -11127.833f, name });
        table.Where(r => r.Column<uint>("guid") == 100u).Set("id", 6u).Update();
        await executor.ExecuteSql(query.Close());

        var result = await executor.ExecuteSelectSql("SELECT * FROM `creature`");
        Assert.AreEqual(1, result.Rows);
        Assert.AreEqual(100u, result.Value<uint>(0, result.ColumnIndex("guid")));
        Assert.AreEqual(6, result.Value<int>(0, result.ColumnIndex("id")));
        Assert.AreEqual(-11127.833f, result.Value<float>(0, result.ColumnIndex("x")));
        Assert.AreEqual(name, result.Value<string>(0, result.ColumnIndex("name")));
    }

    [Test]
    public async Task FailedQueryChangesNothing()
    {
        Assert.ThrowsAsync<IMySqlExecutor.QueryFailedDatabaseException>(() =>
            executor.ExecuteSql("INSERT INTO `creature` (`guid`) VALUES (1); INSERT INTO `missing` VALUES (1);"));
        Assert.AreEqual(0, await Count());
    }

    [Test]
    public async Task RollbackChangesNothing()
    {
        await executor.ExecuteSql("INSERT INTO `creature` (`guid`) VALUES (1)", true);
        Assert.AreEqual(0, await Count());
    }

    [Test]
    public async Task ManyRowsAtOnce()
    {
        const int rows = 20000;
        await executor.ExecuteSql("INSERT INTO `creature` (`guid`, `id`) VALUES " + string.Join(", ", Enumerable.Range(1, rows).Select(i => $"({i}, {i % 3})")));
        Assert.AreEqual(rows, await Count());

        var half = string.Join(" OR ", Enumerable.Range(1, rows / 2).Select(i => $"(`guid` = {i} AND `id` = {i % 3})"));
        Assert.AreEqual(rows / 2, await Count(half));
        Assert.AreEqual(rows / 2, await Count($"(1 = 1) AND ({half}) ORDER BY 1"));
        await executor.ExecuteSql($"DELETE FROM `creature` WHERE {half};");
        Assert.AreEqual(rows / 2, await Count());
    }

    [Test]
    public async Task FunctionsOfMySql()
    {
        var result = await executor.ExecuteSelectSql("SELECT CONCAT('a', 1, 'b'), CONCAT('a', NULL), IF(1 > 2, 'x', 'y'), GREATEST(1, 5, 3), LEAST(2, 1.5), 'Abc' REGEXP '^a', 5 / 2, UNIX_TIMESTAMP(FROM_UNIXTIME(1000))");
        CollectionAssert.AreEqual(new object?[] { "a1b", null, "y", 5L, 1.5, 1L, 2.5, 1000L }, Enumerable.Range(0, result.Columns).Select(i => result.Value(0, i)));
    }

    [Test]
    public async Task Schema()
    {
        CollectionAssert.AreEquivalent(new[] { "creature", "gossip" }, await executor.GetTables());
        Assert.AreEqual(1, (await executor.ExecuteSelectSql("SHOW TABLES LIKE 'goss%'")).Rows);

        var columns = await executor.GetTableColumns("creature");
        CollectionAssert.AreEqual(new[] { "guid", "id", "x", "name" }, columns.Select(c => c.ColumnName));
        CollectionAssert.AreEqual(new[] { true, false, false, false }, columns.Select(c => c.PrimaryKey));
        CollectionAssert.AreEqual(new[] { false, false, false, true }, columns.Select(c => c.Nullable));
        CollectionAssert.AreEqual(new object?[] { null, 7L, 0.5f, null }, columns.Select(c => c.DefaultValue));

        var referencing = await executor.ExecuteSelectSql("SELECT `TABLE_NAME`, `COLUMN_NAME` FROM `information_schema`.`COLUMNS` WHERE `TABLE_SCHEMA` = 'main' AND `COLUMN_NAME` = 'condition_id'");
        Assert.AreEqual("gossip", referencing.Value<string>(0, 0));
    }

    [Test]
    public void MissingFileIsNotCreated()
    {
        var missing = file + ".missing";
        Assert.ThrowsAsync<IMySqlExecutor.CannotConnectToDatabaseException>(() => CreateExecutor(missing).ExecuteSelectSql("SELECT 1"));
        Assert.IsFalse(File.Exists(missing));
    }
}
