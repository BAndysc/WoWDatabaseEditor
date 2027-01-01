using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using NSubstitute;
using NUnit.Framework;
using WDE.Common.Database;
using WDE.Common.Services.Mcp;
using WDE.PacketViewer.Extraction.Drafts.Models;
using WDE.PacketViewer.Extraction.Verification;
using WDE.SqlInterpreter;
using WDE.SqlInterpreter.Changes;

namespace WDE.PacketViewer.Test.Extraction;

public class SqlDraftsTests
{
    private ISqlScriptReader reader = null!;
    private SqlDrafts drafts = null!;

    [SetUp]
    public void SetUp()
    {
        reader = Substitute.For<ISqlScriptReader>();
        reader.Read(Arg.Any<SqlChanges>(), Arg.Any<CancellationToken>()).Returns(Task.FromResult<IReadOnlyList<SqlScript>>([]));
        var executor = Substitute.For<IMySqlExecutor>();
        executor.IsConnected.Returns(true);
        executor.GetTableColumns(CreatureTextRow.Table).Returns(Task.FromResult<IList<MySqlDatabaseColumn>>(
        [
            Column("CreatureID", "int", isKey: true), Column("GroupID", "tinyint", isKey: true), Column("ID", "tinyint", isKey: true), Column("Text", "longtext"), Column("Type", "tinyint"),
            Column("Language", "tinyint"), Column("Probability", "float", "100"), Column("Emote", "int"), Column("Sound", "int"), Column("BroadcastTextId", "int")
        ]));
        executor.GetTableColumns("creature_template").Returns(Task.FromResult<IList<MySqlDatabaseColumn>>([Column("entry", "int", isKey: true), Column("SpellList", "int")]));
        drafts = new SqlDrafts(new Lazy<IQueryEvaluator>(() => new BaseQueryEvaluator("world", null, DataDatabaseType.World)), new Lazy<IEnumerable<ISqlScriptReader>>(() => [reader]), new Lazy<IMySqlExecutor>(() => executor));
    }

    private static MySqlDatabaseColumn Column(string name, string type, string? value = null, bool isKey = false) => new() { ColumnName = name, DatabaseType = type, DefaultValue = value, PrimaryKey = isKey };

    [Test]
    public async Task RowsOfTablesAreDraftsWithTheDefaultsOfTheDatabase()
    {
        var (scripts, _) = await drafts.Join("INSERT INTO `creature_text` (`creatureid`, `GroupID`, `Text`, `Type`) VALUES (5, 1, 'Hello', 12), (5, 2, 'Bye', 14);", ScriptDrafts.None, default);

        var rows = scripts.RowsOf<CreatureTextRow>(CreatureTextRow.Table).ToList();
        Assert.That(rows.Select(r => (r.Entry, r.Group, r.Text, r.Type, r.Probability)), Is.EqualTo(new[] { (5u, 1L, "Hello", 12, 100), (5u, 2L, "Bye", 14, 100) }));
    }

    [Test]
    public async Task NumbersOfSingleRowsAreUpdates()
    {
        var (scripts, _) = await drafts.Join("UPDATE `creature_template` SET `SpellList` = 700, `AIName` = 'EventAI' WHERE `Entry` = 7; UPDATE `creature_template` SET `SpellList` = 1 WHERE `name` = 5;", ScriptDrafts.None, default);

        var update = scripts.UpdatesOf("creature_template").Single();
        Assert.That(update.Key, Is.EqualTo(new long[] { 7 }));
        Assert.That(update.Fields, Is.EqualTo(new Dictionary<string, long> { ["SpellList"] = 700 }));
    }

    [Test]
    public async Task ScriptsOfTheReadersComeWithTheOthers()
    {
        reader.Read(Arg.Any<SqlChanges>(), Arg.Any<CancellationToken>()).Returns(Task.FromResult<IReadOnlyList<SqlScript>>([new SqlScript("a", ScriptTools.EventAiUpdate, JsonSerializer.SerializeToElement(1), [])]));
        var given = new ScriptDrafts([new ToolCall(ScriptTools.DbScriptUpdate, JsonSerializer.SerializeToElement(2))]);

        var (scripts, notes) = await drafts.Join("UPDATE `creature_template` SET `SpellList` = 700 WHERE `entry` = 7;", given, default);

        Assert.That(scripts.All.Select(d => d.Tool), Is.EqualTo(new[] { ScriptTools.DbScriptUpdate, ScriptTools.EventAiUpdate, ScriptTools.TableChange }));
        Assert.That(notes, Is.Empty);
    }

    [Test]
    public async Task WithoutSqlTheDraftsStayAsTheyAre() => Assert.That((await drafts.Join(null, ScriptDrafts.None, default)).Scripts, Is.SameAs(ScriptDrafts.None));

    [Test]
    public void SqlWithoutRowsIsAnError() => Assert.ThrowsAsync<McpToolException>(() => drafts.Join("SELECT 1;", ScriptDrafts.None, default));
}
