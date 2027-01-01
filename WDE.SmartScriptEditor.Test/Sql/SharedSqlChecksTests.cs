#nullable enable
using System;
using System.Linq;
using System.Threading.Tasks;
using NSubstitute;
using NUnit.Framework;
using WDE.Common.Database;
using WDE.Common.Services;
using WDE.SqlInterpreter;
using WDE.SqlInterpreter.Changes;

namespace WDE.SmartScriptEditor.Test.Sql;

public class SharedSqlChecksTests
{
    private const uint SummonSpell = 45420, Victim = 25423;

    private static SqlChanges Read(string sql) => SqlChanges.Read(new BaseQueryEvaluator("world", null, DataDatabaseType.World), sql);

    private static IMySqlExecutor DatabaseWith(string[] columns, params long[][] rows)
    {
        var result = Substitute.For<IDatabaseSelectResult>();
        result.Columns.Returns(columns.Length);
        result.Rows.Returns(rows.Length);
        result.ColumnName(Arg.Any<int>()).Returns(c => columns[c.Arg<int>()]);
        result.Value(Arg.Any<int>(), Arg.Any<int>()).Returns(c => rows[c.ArgAt<int>(0)][c.ArgAt<int>(1)]);
        var executor = Substitute.For<IMySqlExecutor>();
        executor.ExecuteSelectSql(Arg.Any<string>()).Returns(Task.FromResult(result));
        return executor;
    }

    [TestCase("DELETE FROM `t` WHERE `id` = 5", true)]
    [TestCase("DELETE FROM `t` WHERE `id` IN (4, 5)", true)]
    [TestCase("DELETE FROM `t` WHERE `id` = 5 AND `type` = 1", true)]
    [TestCase("DELETE FROM `t` WHERE `id` = 5 AND `type` = 2", false)]
    [TestCase("DELETE FROM `t` WHERE `id` = 6", false)]
    [TestCase("DELETE FROM `other` WHERE `id` = 5", false)]
    [TestCase("DELETE FROM `t` WHERE `id` >= 5", true)]
    [TestCase("DELETE FROM `t` WHERE `id` > 5", false)]
    [TestCase("DELETE FROM `t` WHERE `id` <> 6", true)]
    [TestCase("DELETE FROM `t` WHERE `id` BETWEEN 4 AND 6", true)]
    [TestCase("DELETE FROM `t` WHERE `id` NOT BETWEEN 4 AND 6", false)]
    [TestCase("DELETE FROM `t` WHERE `id` NOT IN (4, 6)", true)]
    [TestCase("delete from t where id = 5 and type = 1", true)]
    [TestCase("DELETE FROM `t` WHERE (`type` = 1 OR `type` = 2) AND NOT (`id` < 5)", true)]
    [TestCase("SET @G = 4; DELETE FROM `t` WHERE `id` BETWEEN @G+1 AND @G+2", true)]
    [TestCase("DELETE FROM `t` WHERE `id` > 1 AND `other` = 3", false, Description = "nobody knows the other column")]
    [TestCase("DELETE FROM `t` WHERE `id` > 1 AND `name` = 'x'", false)]
    [TestCase("DELETE FROM `t` WHERE `id` > `type`", false)]
    public void KnowsWhichRowsAreDeleted(string sql, bool isDeleted) =>
        Assert.That(Read(sql + ";").Deletes("t", column => column switch { "id" => 5, "type" => 1, _ => null }), Is.EqualTo(isDeleted));

    [TestCase("(48610, 1, 27371)", 1)]
    [TestCase("(48610, 1, 27371), (48610, 1, 27354)", 0)]
    public async Task TellsTargetsOfSpellsWhichAreLost(string rows, int problems)
    {
        var database = DatabaseWith(["entry", "type", "targetEntry"], [48610, 1, 27354]);
        var sql = Read($"DELETE FROM `spell_script_target` WHERE `entry` = 48610; INSERT INTO `spell_script_target` (`entry`, `type`, `targetEntry`) VALUES {rows};");
        var found = await SpellTargetChecks.ProblemsOfMangos(sql, database);
        Assert.That(found, Has.Count.EqualTo(problems));
        Assert.That(found, Is.All.Contains("creature 27354"));
    }

    [Test]
    public async Task ANewTargetNextToTheOldOneIsNoLoss()
    {
        var database = DatabaseWith(["entry", "type", "targetEntry"], [48610, 1, 27354]);
        Assert.That(await SpellTargetChecks.ProblemsOfMangos(Read("INSERT INTO `spell_script_target` (`entry`, `type`, `targetEntry`) VALUES (48610, 1, 27371);"), database), Is.Empty);
    }

    [TestCase(31, 1)]
    [TestCase(9, 0)]
    public async Task OnlyConditionsAboutObjectsAreTargets(int asks, int problems)
    {
        var database = DatabaseWith(["SourceTypeOrReferenceId", "SourceEntry", "ConditionTypeOrReference", "ConditionValue1", "ConditionValue2"], [13, 78348, asks, 3, 100]);
        var sql = Read("DELETE FROM `conditions` WHERE `SourceTypeOrReferenceId` = 13 AND `SourceEntry` = 78348; " +
                       "INSERT INTO `conditions` (`SourceTypeOrReferenceId`, `SourceEntry`, `ConditionTypeOrReference`, `ConditionValue1`, `ConditionValue2`) VALUES (13, 78348, 31, 3, 200);");
        Assert.That(await SpellTargetChecks.ProblemsOfTrinity(sql, database), Has.Count.EqualTo(problems));
    }

    [TestCase("DELETE FROM `t` WHERE `id` >= 5", 0)]
    [TestCase("DELETE FROM `t` WHERE `id` IN (SELECT `id` FROM `b`)", 1)]
    [TestCase("DELETE FROM `t` WHERE `name` LIKE 'a%'", 1)]
    [TestCase("DELETE FROM `t` WHERE `id` > `type`", 1)]
    public void TellsWhatItDoesNotRead(string sql, int count)
    {
        Assert.That(Read(sql + ";").NotUnderstood, Has.Count.EqualTo(count));
        // (sessions have to keep every statement whose rows they don't know one by one)
        new BaseQueryEvaluator("world", null, DataDatabaseType.World).Extract(sql + ";", out var notUnderstood);
        Assert.That(notUnderstood, Has.Count.EqualTo(1));
    }

    private static IDbcSpellService SpellsWith(TimeSpan duration)
    {
        var spells = Substitute.For<IDbcSpellService>();
        spells.SpellCount.Returns(1);
        spells.GetSpellId(0).Returns(SummonSpell);
        spells.GetSpellEffectsCount(SummonSpell).Returns(1);
        spells.GetSpellEffectType(SummonSpell, 0).Returns(SpellEffectType.Summon);
        spells.GetSpellEffectMiscValueA(SummonSpell, 0).Returns(Victim);
        spells.GetSpellDuration(SummonSpell).Returns(duration);
        return spells;
    }

    [TestCase(30000, 31000, false, "never")]
    [TestCase(30000, 31000, true, "not always")]
    [TestCase(29000, 31000, false, "not always")]
    [TestCase(29000, 29000, false, null)]
    [TestCase(30000, 30000, true, null)]
    public void TellsTimersWhichAreLongerThanTheSummon(int min, int max, bool actsAtItsEnd, string? problem)
    {
        var found = SummonTime.Find(SpellsWith(TimeSpan.FromSeconds(30)), Victim)!.Value.ProblemOf(Victim, min, max, actsAtItsEnd);
        Assert.That(found, problem == null ? Is.Null : Does.Contain(problem));
    }

    [Test]
    public void ASummonWithoutAnEndHasNoTime()
    {
        Assert.That(SummonTime.Find(SpellsWith(TimeSpan.MaxValue), Victim), Is.Null);
        Assert.That(SummonTime.Find(SpellsWith(TimeSpan.FromSeconds(30)), Victim + 1), Is.Null);
    }
}
