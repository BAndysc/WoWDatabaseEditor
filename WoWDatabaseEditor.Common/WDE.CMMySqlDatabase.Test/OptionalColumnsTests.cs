using System;
using System.IO;
using System.Linq;
using LinqToDB;
using LinqToDB.Data;
using NUnit.Framework;
using WDE.CMMySqlDatabase.Models;
using WDE.CMMySqlDatabase.Models.Classic;
using WDE.Common.Database;

namespace WDE.CMMySqlDatabase.Test;

public class OptionalColumnsTests
{
    private string file = null!;

    [SetUp]
    public void Setup() => file = Path.Combine(TestContext.CurrentContext.WorkDirectory, Guid.NewGuid() + ".sqlite");

    [TearDown]
    public void TearDown() => File.Delete(file);

    private ICreatureModelInfo ReadModel(string columns, string values)
    {
        using var database = new DataConnection(ProviderName.SQLiteMS, $"Data Source={file};Pooling=False");
        database.Execute($"CREATE TABLE `creature_model_info` ({columns})");
        database.Execute($"INSERT INTO `creature_model_info` VALUES ({values})");
        database.AddMappingSchema(OptionalColumns.MappingFor(database, typeof(CreatureModelInfoWoTLK)));
        return database.GetTable<CreatureModelInfoWoTLK>().Single(m => m.DisplayId == 49);
    }

    [Test]
    public void ReadsTheSizesOfAnOlderDatabase()
    {
        var model = ReadModel("modelid INTEGER, bounding_radius REAL, combat_reach REAL, gender INTEGER", "49, 0.5, 1.5, 1");
        Assert.That(model.IsSizeKnown);
        Assert.That((model.BoundingRadius, model.CombatReach, model.Gender), Is.EqualTo((0.5f, 1.5f, 1u)));
    }

    [Test]
    public void TellsThatANewerDatabaseHasNoSizes()
    {
        var model = ReadModel("modelid INTEGER, gender INTEGER", "49, 1");
        Assert.That(model.IsSizeKnown, Is.False);
        Assert.That(model.Gender, Is.EqualTo(1));
    }

    [TestCase("Scale REAL", "2.5", 2.5f, 1f)]
    [TestCase("DisplayIdScale1 REAL, DisplayIdScale2 REAL", "1, 0.5", 1f, 0.5f)]
    public void ReadsTheScalesWhichTheDatabaseHas(string columns, string values, float scale, float scaleOfSecondModel)
    {
        using var database = new DataConnection(ProviderName.SQLiteMS, $"Data Source={file};Pooling=False");
        database.Execute($"CREATE TABLE `creature_template` (Entry INTEGER, {columns})");
        database.Execute($"INSERT INTO `creature_template` VALUES (1, {values})");
        database.AddMappingSchema(OptionalColumns.MappingFor(database, typeof(CreatureTemplateClassic)));
        var mapped = database.MappingSchema.GetEntityDescriptor(typeof(CreatureTemplateClassic)).Columns.Select(c => c.ColumnName).ToList();
        var template = new CreatureTemplateClassic();
        if (mapped.Contains("Scale"))
            template.Scale = database.GetTable<CreatureTemplateClassic>().Select(t => t.Scale).Single();
        if (mapped.Contains("DisplayIdScale2"))
            template.ModelScale2 = database.GetTable<CreatureTemplateClassic>().Select(t => t.ModelScale2).Single();
        Assert.That((template.Scale, template.GetModelScale(1)), Is.EqualTo((scale, scaleOfSecondModel)));
    }
}
