using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using WDE.Common.Database;
using WDE.DatabaseEditors.Data;
using WDE.DatabaseEditors.Data.Structs;

namespace WDE.DatabaseEditors.Test.Services;

public class OptionalDefinitionPartsTests
{
    private static DatabaseTableDefinitionJson Definition(bool isOptional = false) => new()
    {
        TableName = "creature", IsOptional = isOptional,
        Groups =
        [
            new() { Name = "always", Fields = [new() { DbColumnName = "entry" }, new() { DbColumnName = "Scale", IsOptional = true }] },
            new() { Name = "new", Fields = [new() { DbColumnName = "extra", ForeignTable = "addon", IsOptional = true }] }
        ]
    };

    private static Func<DatabaseTable, IReadOnlySet<string>?> Database(params (string table, string[] columns)[] tables) => table =>
        tables.Where(t => t.table == table.Table).Select(t => t.columns.ToHashSet(StringComparer.OrdinalIgnoreCase)).FirstOrDefault();

    private static string ColumnsOf(DatabaseTableDefinitionJson definition) => string.Join(",", definition.Groups.SelectMany(g => g.Fields).Select(f => f.DbColumnName));

    [Test]
    public void KeepsWhatTheDatabaseHas()
    {
        var definition = Definition();
        Assert.That(definition.FitTo(Database(("creature", ["ENTRY", "scale"]), ("addon", ["extra"]))));
        Assert.That(ColumnsOf(definition), Is.EqualTo("entry,Scale,extra"));
    }

    [Test]
    public void TakesOutMissingColumnsAndEmptyGroups()
    {
        var definition = Definition();
        Assert.That(definition.FitTo(Database(("creature", ["entry"]), ("addon", ["guid"]))));
        Assert.That(ColumnsOf(definition), Is.EqualTo("entry"));
        Assert.That(definition.Groups, Has.Count.EqualTo(1));
    }

    [Test]
    public void KeepsARequiredColumnWhichIsMissing()
    {
        var definition = Definition();
        definition.FitTo(Database(("creature", ["id"]), ("addon", ["extra"])));
        Assert.That(ColumnsOf(definition), Is.EqualTo("entry,extra"));
    }

    [Test]
    public void KeepsEverythingWithoutADatabase()
    {
        var definition = Definition(isOptional: true);
        Assert.That(definition.FitTo(Database()));
        Assert.That(ColumnsOf(definition), Is.EqualTo("entry,Scale,extra"));
    }

    [Test]
    public void TellsAMissingTable() => Assert.That(Definition(isOptional: true).FitTo(Database(("creature", []))), Is.False);

    [Test]
    public void AsksOnlyForTablesWithOptionalParts()
    {
        Assert.That(Definition().TablesWithOptionalParts().Select(t => t.Table), Is.EqualTo(new[] { "creature", "addon" }));
        Assert.That(new DatabaseTableDefinitionJson { TableName = "a", Groups = [] }.HasOptionalParts(), Is.False);
    }
}
