using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using NSubstitute;
using NUnit.Framework;
using WDE.Common.Database;
using WDE.Common.Parameters;
using WDE.Common.Services;
using WDE.DbScriptsEditor.Data;
using WDE.DbScriptsEditor.Editor;
using WDE.DbScriptsEditor.Models;
using WDE.DbScriptsEditor.Providers;
using WDE.SqlInterpreter;
using WDE.SqlInterpreter.Changes;

namespace WDE.DbScriptsEditor.Test
{
    public class DbScriptSqlReaderTests
    {
        private const string Columns = "(`id`, `delay`, `command`, `datalong`, `comments`)";

        private IDbScriptDatabaseProvider scripts = null!;
        private IDatabaseProvider database = null!;
        private DbScriptSqlReader reader = null!;

        [SetUp]
        public async Task SetUp()
        {
            var factory = Substitute.For<IParameterFactory>();
            factory.Factory(Arg.Any<string>()).Returns(Parameter.Instance);
            var data = new DbScriptDataManager(new DbScriptDataProvider(new TestRuntimeDataService()), factory,
                Substitute.For<IMangosConditionService>(), Substitute.For<IMangosDatabaseProvider>(), Substitute.For<ITableEditorPickerService>());
            await data.Initialize();
            database = Substitute.For<IDatabaseProvider>();
            scripts = Substitute.For<IDbScriptDatabaseProvider>();
            scripts.GetScript(Arg.Any<DbScriptType>(), Arg.Any<uint>()).Returns(Task.FromResult<IReadOnlyList<IDbScriptLine>>([]));
            reader = new DbScriptSqlReader(new(() => scripts), new(() => data), new(() => factory), new(() => database));
        }

        private static SqlChanges Read(string sql) => SqlChanges.Read(new BaseQueryEvaluator("world", null, DataDatabaseType.World), sql);

        private async Task<IReadOnlyList<string?>> StepsOf(string sql)
        {
            var script = (await reader.Read(Read(sql), CancellationToken.None)).Single();
            return script.Arguments.GetProperty("rows").EnumerateArray().Where(r => r.GetProperty("kind").GetString() == "Step").Select(r => r.GetProperty("command").ToString()).ToList();
        }

        [Test]
        public async Task RowsWhichStayBelongToTheScript()
        {
            scripts.GetScript(DbScriptType.Relay, 7).Returns(Task.FromResult<IReadOnlyList<IDbScriptLine>>([new AbstractDbScriptLine { Id = 7, Delay = 0, Command = 1 }]));
            var insert = $"INSERT INTO `dbscripts_on_relay` {Columns} VALUES (7, 1000, 14, 5, '');";

            Assert.That(await StepsOf(insert), Is.EqualTo(new[] { "1", "14" }));
            Assert.That(await StepsOf("DELETE FROM `dbscripts_on_relay` WHERE `id` = 7; " + insert), Is.EqualTo(new[] { "14" }));
        }

        [TestCase("`command`, `dataint`, `dataint3`", "42, 100, -1", "accepted: 0 or more")]
        [TestCase("`command`, `dataint`, `dataint3`", "42, 100, 0", null)]
        [TestCase("`command`, `datalong`, `datalong2`", "7, 5, 101", "between 5 and 100")]
        [TestCase("`command`, `datalong`", "20, 7", "accepted: 0 - 4, 15, 18")]
        [TestCase("`command`, `datalong`", "20, 15", null)]
        [TestCase("`command`, `datalong`, `x`", "10, 5, 1", null)]
        [TestCase("`command`, `datalong`, `x`", "10, 6, 1", "creature 6 does not exist")]
        [TestCase("`command`, `datalong`, `buddy_entry`, `search_radius`", "1, 5, 6, 20", "creature 6 does not exist")]
        [TestCase("`command`, `datalong`, `buddy_entry`, `search_radius`", "1, 5, 5, 20", null)]
        public async Task RowsWhichTheServerSkipsAreTold(string columns, string row, string? problem)
        {
            database.GetCreatureTemplate(5).Returns(Task.FromResult<ICreatureTemplate?>(Substitute.For<ICreatureTemplate>()));
            database.GetCreatureTemplate(6).Returns(Task.FromResult<ICreatureTemplate?>(null));
            var script = (await reader.Read(Read($"INSERT INTO `dbscripts_on_relay` (`id`, {columns}) VALUES (7, {row});"), CancellationToken.None)).Single();
            var errors = script.Problems.Where(p => p.Message.Contains("skips this row")).Select(p => p.Message).ToList();
            Assert.That(errors, problem == null ? Is.Empty : Has.Count.EqualTo(1).And.One.Contains(problem).IgnoreCase);
        }

        [Test]
        public async Task PointsWithoutTheirScriptAreTold()
        {
            const string points = "INSERT INTO `creature_movement_template` (`Entry`, `Point`, `ScriptId`) VALUES (5, 1, 501), (5, 2, 0), (5, 3, 502);";
            var problems = await reader.CheckOthers(Read(points + $"INSERT INTO `dbscripts_on_creature_movement` {Columns} VALUES (501, 0, 1, 5, '');"));
            Assert.That(problems.Single().Message, Does.Contain("502").And.Not.Contain("501"));
        }
    }
}
