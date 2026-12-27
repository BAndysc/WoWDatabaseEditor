using System.Collections.Generic;
using System.Linq;
using NSubstitute;
using NUnit.Framework;
using WDE.Common.Database;
using WDE.Common.Parameters;
using WDE.Common.Services;
using WDE.DatabaseEditors.Data.Structs;
using WDE.DatabaseEditors.Models;
using WDE.DatabaseEditors.Services;

namespace WDE.DatabaseEditors.Test.Services;

public class AutoCommentTests
{
    private static readonly ColumnFullName Entry = new(null, "entry"), Text = new(null, "text"), Comment = new(null, "comment");

    private readonly CommentGeneratorService generator = new(Substitute.For<ICreatureStatCalculatorService>(), Substitute.For<IParameterFactory>());

    private readonly DatabaseTableDefinitionJson definition = new()
    {
        DataDatabaseType = DataDatabaseType.World, TableName = "texts", RecordMode = RecordMode.MultiRecord, PrimaryKey = [Entry],
        Groups =
        [
            new DatabaseColumnsGroupJson
            {
                Fields =
                [
                    new() { DbColumnName = Entry.ColumnName, ValueType = "int" }, new() { DbColumnName = Text.ColumnName, ValueType = "string" },
                    new() { DbColumnName = Comment.ColumnName, ValueType = "string", CanBeNull = true, AutogenerateComment = "str(this.entry)" }
                ]
            }
        ]
    };

    [OneTimeSetUp]
    public void Setup() => definition.TableColumns = definition.Groups.SelectMany(g => g.Fields).ToDictionary(f => f.DbColumnFullName);

    private DatabaseEntity Load(string? comment, bool exists = true)
    {
        var entity = new DatabaseEntity(exists, new DatabaseKey(7), new Dictionary<ColumnFullName, IDatabaseField>
        {
            [Entry] = new DatabaseField<long>(Entry, new ValueHolder<long>(7, false)), [Text] = new DatabaseField<string>(Text, new ValueHolder<string>("Hello", false)),
            [Comment] = new DatabaseField<string>(Comment, new ValueHolder<string>(comment, comment == null))
        }, null);
        new DatabaseTableData(definition, [entity]).StripAutoComments(generator);
        return entity;
    }

    private string? Final(DatabaseEntity entity) => generator.GenerateFinalComment(entity, definition, Comment);

    [TestCase("Kobold - Say on Aggro")]
    [TestCase("7 // on aggro")]
    [TestCase(null)]
    public void ACommentNobodyChangedStays(string? comment)
    {
        var entity = Load(comment);
        Assert.That(Final(entity), Is.EqualTo(comment));
        entity.SetTypedCellOrThrow(Text, "Bye");
        Assert.That(Final(entity), Is.EqualTo(comment));
    }

    [Test]
    public void AChangedCommentIsGenerated()
    {
        var entity = Load("Kobold - Say on Aggro");
        entity.SetTypedCellOrThrow(Comment, "mine");
        Assert.That(Final(entity), Is.EqualTo("7 // mine"));
    }

    [Test]
    public void ACommentFollowsWhatItIsGeneratedFrom()
    {
        var entity = Load("7 // on aggro");
        entity.SetTypedCellOrThrow(Entry, 8L);
        Assert.That(Final(entity), Is.EqualTo("8 // on aggro"));
    }

    [Test]
    public void ANewRowGetsAComment() => Assert.That(Final(Load(null, false)), Is.EqualTo("7"));
}
