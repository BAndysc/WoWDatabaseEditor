#nullable enable
using System.Collections.Generic;
using System.Linq;
using NSubstitute;
using NUnit.Framework;
using WDE.Common.CoreVersion;
using WDE.Common.Database;
using WDE.SmartScriptEditor.Data;
using WDE.SqlInterpreter;
using WDE.SqlInterpreter.Changes;
using WDE.TrinitySmartScriptEditor.Sql;

namespace WDE.SmartScriptEditor.Test.Sql;

public class SmartSqlChecksTests
{
    private const int Update = 0, Accepted = 19, DataSet = 38, Link = 61, Unknown = 200;
    private const string Columns = "INSERT INTO `smart_scripts` (`entryorguid`, `source_type`, `id`, `link`, `event_type`, `event_param1`, `action_type`, `action_param1`, `target_type`) VALUES ";

    private ISmartDataManager data = null!;

    [SetUp]
    public void SetUp()
    {
        data = Substitute.For<ISmartDataManager>();
        data.Contains(Arg.Any<SmartType>(), Arg.Any<int>()).Returns(c => c.Arg<int>() != Unknown);
        Add(Update, "Update", null);
        Add(Accepted, "Accepted", new DataJsonInvoker { Name = "Player", Types = SmartSourceTargetType.Player });
        Add(DataSet, "Data set", new DataJsonInvoker { Name = "Sender", Types = SmartSourceTargetType.Creature });
    }

    private void Add(int id, string name, DataJsonInvoker? invoker) =>
        data.TryGetRawData(SmartType.SmartEvent, id, out Arg.Any<SmartGenericJsonData>()).Returns(c =>
        {
            c[2] = new SmartGenericJsonData { Id = id, NameReadable = name, Invoker = invoker };
            return true;
        });

    private static SqlChanges ChangesOf(string sql) => SqlChanges.Read(new BaseQueryEvaluator("world", null, DataDatabaseType.World), sql);

    private static SmartSqlContent Read(string sql) => SmartSqlContent.Read(ChangesOf(sql));

    private List<string> OfLists(string sql)
    {
        var scripts = Read(sql).Scripts;
        var checks = new SmartSqlListChecks(data);
        var calls = SmartSqlListChecks.CallsOf(scripts).ToList();
        return [.. calls.Select(checks.ProblemOf).OfType<string>(), .. scripts.Where(s => s.Key.Type == SmartScriptType.TimedActionList)
            .SelectMany(s => checks.ProblemsOf(s.Value, calls.Where(c => c.List == s.Key.EntryOrGuid).ToList()))];
    }

    [Test]
    public void AccessoriesNeedASpellForAClick()
    {
        var content = Read("INSERT INTO `vehicle_template_accessory` (`entry`, `accessory_entry`, `seat_id`) VALUES (1, 5, 0), (1, 6, 1), (2, 5, 0); INSERT INTO `npc_spellclick_spells` (`npc_entry`, `spell_id`) VALUES (2, 46598);");
        Assert.That(content.AccessoriesWithoutClick, Is.EqualTo(new uint[] { 1 }));
    }

    [TestCase(31, 3, true)]
    [TestCase(31, 4, true)]
    [TestCase(31, 6, false)]
    [TestCase(51, 6, true)]
    [TestCase(51, 4, false)]
    [TestCase(32, 16, true)]
    [TestCase(32, 64, false)]
    [TestCase(52, 64, true)]
    [TestCase(52, 0, false)]
    [TestCase(47, 6, true)]
    public void ConditionsTakeOnlySomeTypesOfObjects(int type, int value, bool isRight)
    {
        var content = Read($"INSERT INTO `conditions` (`SourceTypeOrReferenceId`, `SourceGroup`, `SourceEntry`, `ConditionTypeOrReference`, `ConditionValue1`) VALUES (22, 1, 42030, {type}, {value});");
        Assert.That(SmartSqlObjectTypeChecks.ProblemsOf(content.Conditions).Count(), Is.EqualTo(isRight ? 0 : 1));
    }

    [Test]
    public void TablesAndColumnsOfAnotherCoreAreTold()
    {
        const string sql = "DELETE FROM `creature_text` WHERE `creatureid` = 1; INSERT INTO `creature_text` (`CreatureID`, `Words`) VALUES (1, 'Hi'); UPDATE `creature` SET `id1` = 5 WHERE `guid` = 1; DELETE FROM `waypoint_path` WHERE `PathId` = 1;";
        var columns = new Dictionary<string, IReadOnlySet<string>>(System.StringComparer.OrdinalIgnoreCase)
        {
            ["creature_text"] = new HashSet<string>(System.StringComparer.OrdinalIgnoreCase) { "CreatureID", "Text" },
            ["creature"] = new HashSet<string>(System.StringComparer.OrdinalIgnoreCase) { "guid", "id" }
        };

        var problems = SqlColumnChecks.ProblemsOf(ChangesOf(sql), columns).ToList();

        Assert.That(problems, Has.Count.EqualTo(3));
        Assert.That(problems, Has.One.Contains("no table waypoint_path"));
        Assert.That(problems, Has.One.Contains("no column words"));
        Assert.That(problems, Has.One.Contains("no column id1"));
    }

    [Test]
    public void ReadsScriptsTextsPathsAndAiNames()
    {
        var content = Read($"""
            SET @E = 50;
            UPDATE `creature_template` SET `AIName` = 'SmartAI' WHERE `entry` IN (@E, 51);
            DELETE FROM `smart_scripts` WHERE `entryorguid` = @E AND `source_type` = 0;
            {Columns} (@E, 0, 1, 0, 0, 5, 1, 0, 1), (@E, 0, 0, 0, 0, 5, 1, 0, 1), (@E*100, 9, 0, 0, 0, 5, 1, 0, 1);
            INSERT INTO `creature_text` (`CreatureID`, `GroupID`, `ID`, `Text`, `Type`) VALUES (@E, 2, 0, 'Hi', 12);
            INSERT INTO `waypoints` (`entry`, `pointid`) VALUES (500, 1), (500, 2);
            """);
        Assert.That(content.Scripts.Keys, Is.EquivalentTo(new[] { new SmartSqlKey(50, SmartScriptType.Creature), new SmartSqlKey(5000, SmartScriptType.TimedActionList) }));
        Assert.That(content.Scripts[new SmartSqlKey(50, SmartScriptType.Creature)].Select(l => l.Id), Is.EqualTo(new[] { 0, 1 }));
        Assert.That(content.Texts, Is.EqualTo(new[] { new SmartSqlText(50, 2, 12) }));
        Assert.That(content.Paths, Is.EqualTo(new[] { new SmartSqlPath(WaypointTables.SmartScriptWaypoint, "waypoints", 500, 2) }));
        Assert.That(content.SetsAiName("creature_template", 51), Is.True);
        Assert.That(content.SetsAiName("creature_template", 52), Is.False);
        Assert.That(content.Deletes(new AbstractSmartScriptLine { EntryOrGuid = 50, Id = 7 }), Is.True);
        Assert.That(content.Problems, Is.Empty);
    }

    [Test]
    public void RowsOfAnUnknownEntryAreNotMixed()
    {
        var content = Read($"{Columns} (@A, 0, 0, 0, 0, 5, 1, 0, 1), (@B, 0, 0, 0, 0, 5, 1, 0, 1);");
        Assert.That(content.Scripts, Is.Empty);
        Assert.That(content.Problems, Has.Count.EqualTo(2));
    }

    [TestCase("(5, 0, 0, 0, 200, 0, 1, 0, 1)", "no event 200")]
    [TestCase("(5, 0, 0, 0, 0, 0, 200, 0, 1)", "no action 200")]
    [TestCase("(5, 0, 0, 0, 0, 0, 0, 0, 1)", "has no action")]
    [TestCase("(5, 0, 0, 1, 0, 0, 1, 0, 1)", "which is missing")]
    [TestCase("(5, 0, 0, 1, 0, 0, 1, 0, 1), (5, 0, 1, 0, 0, 0, 1, 0, 1)", "not of the event 61")]
    [TestCase("(5, 0, 1, 0, 61, 0, 1, 0, 1)", "no row links to it")]
    [TestCase("(5, 0, 0, 1, 0, 0, 1, 0, 1), (5, 0, 1, 0, 61, 0, 1, 0, 1)", null)]
    public void RowsWhichGetLost(string rows, string? expected)
    {
        var problems = SmartSqlRowChecks.ProblemsOf(Read($"{Columns} {rows};").Scripts.Values.Single(), data).ToList();
        if (expected == null)
            Assert.That(problems, Is.Empty);
        else
            Assert.That(problems.Single(), Does.Contain(expected));
    }

    [Test]
    public void ConditionsWhichStayBehind()
    {
        AbstractSmartScriptLine Row(int id, int action, int eventType = Update) => new() { Id = id, EventType = eventType, ActionType = action };
        ISmartScriptLine[] before = [Row(0, 1), Row(1, 2), Row(2, 3)], after = [Row(0, 1), Row(1, 4), Row(5, 6, Link)];
        List<string> Of(int[] added, int[] kept) => [.. SmartSqlConditionChecks.ProblemsOf(added, kept, before, after)];
        Assert.That(Of([0, 1], [0]), Is.Empty);
        Assert.That(Of([], [1]).Single(), Does.Contain("does something else"));
        Assert.That(Of([], [2]).Single(), Does.Contain("the row is gone"));
        Assert.That(Of([2], []).Single(), Does.Contain("there is no such row"));
        Assert.That(Of([5], []).Single(), Does.Contain("run by a link"));
    }

    [Test]
    public void ReadsConditions()
    {
        var key = new SmartSqlKey(5, SmartScriptType.Creature);
        var content = Read("DELETE FROM `conditions` WHERE `SourceTypeOrReferenceId`=22 AND `SourceEntry`=5; INSERT INTO `conditions` (`SourceTypeOrReferenceId`, `SourceGroup`, `SourceEntry`, `SourceId`) VALUES (22, 3, 5, 0), (13, 1, 5, 0);");
        Assert.That(content.RowsWithConditions(key), Is.EqualTo(new[] { 2 }));
        Assert.That(content.DeletesConditionsOf(key, 0), Is.True);
        Assert.That(content.DeletesConditionsOf(new SmartSqlKey(6, SmartScriptType.Creature), 0), Is.False);
        var ofRow = Read("DELETE FROM `conditions` WHERE `SourceTypeOrReferenceId`=22 AND `SourceEntry`=5 AND `SourceGroup`=2;");
        Assert.That((ofRow.DeletesConditionsOf(key, 1), ofRow.DeletesConditionsOf(key, 2)), Is.EqualTo((true, false)));
    }

    [TestCase("DELETE FROM `smart_scripts` WHERE `entryorguid`=5 AND `source_type`=0", "")]
    [TestCase("DELETE FROM `smart_scripts` WHERE `entryorguid`=5 AND `source_type`=0 AND `id`=1", "0:10 2:10")]
    [TestCase("DELETE FROM `smart_scripts` WHERE `entryorguid`=5 AND `source_type`=0 AND `id`>=1", "0:10")]
    [TestCase("DELETE FROM `smart_scripts` WHERE `entryorguid`=5 AND `source_type`=9", "0:10 1:10 2:10")]
    [TestCase("UPDATE `smart_scripts` SET `action_type`=11 WHERE `entryorguid`=5 AND `source_type`=0 AND `id`=1", "0:10 1:11 2:10")]
    [TestCase("UPDATE `smart_scripts` SET `action_type`=11 WHERE `entryorguid`=5 AND `id` BETWEEN 1 AND 2", "0:10 1:11 2:11")]
    public void OnlyTheRowsOfTheStatementChange(string sql, string after)
    {
        ISmartScriptLine[] before = [.. Enumerable.Range(0, 3).Select(id => new AbstractSmartScriptLine { EntryOrGuid = 5, Id = id, ActionType = 10 })];
        var script = Read(sql + ";").ScriptAfter(new SmartSqlKey(5, SmartScriptType.Creature), before);
        Assert.That(string.Join(" ", script.Select(l => $"{l.Id}:{l.ActionType}")), Is.EqualTo(after));
        Assert.That(before.Select(l => l.ActionType), Is.All.EqualTo(10));
    }

    [Test]
    public void AScriptWhoseRowsAreOnlyChangedIsRead() =>
        Assert.That(Read("UPDATE `smart_scripts` SET `link`=0 WHERE `entryorguid`=500 AND `source_type`=9 AND `id`=1;").Scripts.Keys, Is.EqualTo(new[] { new SmartSqlKey(500, SmartScriptType.TimedActionList) }));

    [TestCase("0,3000,6000,9000,12000,15000", true)]
    [TestCase("0,3000,6000,2000,12000,15000", false, Description = "a shorter one: they are differences")]
    [TestCase("3000,3000,3000,3000,3000,3000", false)]
    [TestCase("0,3000,6000", false, Description = "too few to tell")]
    public void TimesFromTheStart(string times, bool isTold)
    {
        var rows = string.Join(", ", times.Split(',').Select((time, i) => $"(500, 9, {i}, 0, 0, {time}, 1, 0, 1)"));
        Assert.That(OfLists($"{Columns} {rows};").Any(p => p.Contains("only rise")), Is.EqualTo(isTold));
    }

    [TestCase(Accepted, null)]
    [TestCase(DataSet, "is the sender, a creature, and not the player")]
    [TestCase(Update, "which has none")]
    public void TheInvokerOfAList(int startedBy, string? expected)
    {
        var problems = OfLists($"{Columns} (5, 0, 0, 1, {startedBy}, 0, 1, 0, 1), (5, 0, 1, 0, {Link}, 0, 80, 500, 1), (500, 9, 0, 0, 0, 0, 33, 7, 7);");
        if (expected == null)
            Assert.That(problems, Is.Empty);
        else
            Assert.That(problems.Single(), Does.Contain(expected));
    }

    [TestCase("(5, 0, 0, 0, 19, 0, 80, 500, 7)", "is a player and has no lists")]
    [TestCase("(5, 0, 0, 0, 19, 0, 80, 500, 1)", null)]
    [TestCase("(500, 9, 0, 0, 0, 0, 80, 501, 1)", "only one at a time")]
    [TestCase("(500, 9, 0, 0, 0, 0, 80, 501, 19)", null, Description = "another creature runs it")]
    public void WhoRunsAList(string row, string? expected)
    {
        var problems = OfLists($"{Columns} {row};");
        if (expected == null)
            Assert.That(problems, Is.Empty);
        else
            Assert.That(problems.Single(), Does.Contain(expected));
    }

    [TestCase("(5, 0, 0, 0, 19, 0, 83, 2, 1)", true)]
    [TestCase("(5, 0, 0, 0, 19, 0, 83, 2, 7)", false, Description = "of somebody else")]
    [TestCase("(5, 0, 0, 0, 19, 0, 80, 500, 1), (500, 9, 0, 0, 0, 0, 83, 2, 1)", true)]
    [TestCase("(5, 0, 0, 0, 19, 0, 80, 500, 1), (500, 9, 0, 0, 0, 0, 83, 2, 1), (500, 9, 1, 0, 0, 0, 82, 2, 1)", false)]
    [TestCase("(5, 0, 0, 0, 19, 0, 83, 2, 1), (5, 0, 1, 0, 58, 0, 41, 0, 1)", false)]
    [TestCase("(5, 0, 0, 0, 19, 0, 83, 2, 1), (6, 0, 0, 0, 6, 0, 82, 2, 19)", false, Description = "another creature gives them back")]
    public void NpcFlagsWhichDontComeBack(string rows, bool isTold)
    {
        var scripts = Read($"{Columns} {rows};").Scripts;
        Assert.That(SmartSqlListChecks.LostNpcFlags(new SmartSqlKey(5, SmartScriptType.Creature), scripts) != null, Is.EqualTo(isTold));
    }
}
