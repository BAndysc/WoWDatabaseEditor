using System;
using System.Linq;
using NSubstitute;
using NUnit.Framework;
using WDE.Common.CoreVersion;
using WDE.Common.Database;
using WDE.Common.Parameters;
using WDE.Common.Services;
using WDE.DatabaseEditors.Data.Structs;
using WDE.DatabaseEditors.Models;
using WDE.DatabaseEditors.QueryGenerators;
using WDE.DatabaseEditors.Services;
using WDE.QueryGenerators.Base;
using WDE.QueryGenerators.Models;

namespace WDE.DatabaseEditors.Test.Services;

public class SharedUpdateTests
{
    private static readonly ColumnFullName Guid = new(null, "guid"), Distance = new(null, "distance"), Movement = new(null, "movement");

    private readonly DatabaseTableDefinitionJson definition = new()
    {
        DataDatabaseType = DataDatabaseType.World, TableName = "spawns", RecordMode = RecordMode.SingleRow, PrimaryKey = [Guid],
        Groups =
        [
            new DatabaseColumnsGroupJson
            {
                Fields = new[] { Guid, Distance, Movement }.Select(c => new DatabaseColumnJson { DbColumnName = c.ColumnName, ValueType = "int" }).ToList()
            }
        ]
    };

    private readonly QueryGenerator generator = new(Substitute.For<ICommentGeneratorService>(), Substitute.For<IParameterFactory>(),
        Substitute.For<IQueryGenerator<ConditionDeleteModel>>(), Substitute.For<IConditionQueryGenerator>(), Substitute.For<IMangosConditionQueryGenerator>(),
        Substitute.For<IMangosUnitConditionQueryGenerator>(), Substitute.For<ICurrentCoreVersion>(), [], []);

    [OneTimeSetUp]
    public void Setup() => definition.TableColumns = definition.Groups.SelectMany(g => g.Fields).ToDictionary(f => f.DbColumnFullName);

    private static DatabaseEntity Row(long guid, long distance, long movement)
    {
        var row = new DatabaseEntity(true, new DatabaseKey(guid), new[] { Guid, Distance, Movement }.ToDictionary(c => c,
            c => (IDatabaseField)new DatabaseField<long>(c, new ValueHolder<long>(c == Guid ? guid : 0, false))), null);
        row.SetTypedCellOrThrow(Distance, distance);
        row.SetTypedCellOrThrow(Movement, movement);
        return row;
    }

    private string[] Updates(params DatabaseEntity[] rows) =>
        generator.GenerateQuery(rows.Select(r => r.Key).ToList(), null, new DatabaseTableData(definition, rows)).QueryString
            .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Where(l => l.StartsWith("UPDATE")).ToArray();

    [Test]
    public void RowsWithTheSameValuesShareAQuery() =>
        Assert.That(Updates(Row(1, 5, 1), Row(2, 8, 1), Row(3, 5, 1)), Is.EqualTo(new[]
        {
            "UPDATE `spawns` SET `distance` = 5, `movement` = 1 WHERE `guid` IN (1, 3);",
            "UPDATE `spawns` SET `distance` = 8, `movement` = 1 WHERE `guid` = 2;"
        }));

    [Test]
    public void RowsWithDifferentColumnsDoNot() => Assert.That(Updates(Row(1, 5, 0), Row(2, 5, 1)), Has.Length.EqualTo(2));

    [Test]
    public void AnUnchangedRowHasNoQuery() => Assert.That(Updates(Row(1, 0, 0), Row(2, 0, 0)), Is.Empty);

    [Test]
    public void ALongListIsSplit() =>
        Assert.That(Updates(Enumerable.Range(1, 200).Select(guid => Row(guid, 5, 1)).ToArray()), Has.Length.EqualTo(2));
}
