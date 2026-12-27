using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using NSubstitute;
using NUnit.Framework;
using WDE.Common;
using WDE.Common.Database;
using WDE.Common.Services.QueryParser;
using WDE.Common.Services.QueryParser.Models;
using WDE.Common.Sessions;
using WDE.LootEditor.Editor;
using WDE.LootEditor.Services;
using WDE.LootEditor.Sessions;
using WDE.LootEditor.Solution.PerLootTemplate;

namespace WDE.LootEditor.Test;

public class LootQueryParserTests
{
    private static readonly DatabaseTable CreatureLoot = DatabaseTable.WorldTable("creature_loot_template");
    private static readonly DatabaseTable Conditions = DatabaseTable.WorldTable("conditions");

    private ISessionService session = null!;
    private ILootEditorPreferences preferences = null!;
    private LootQueryParser parser = null!;
    private List<LootTemplateSolutionItem> items = null!;
    private IQueryParsingContext context = null!;

    [SetUp]
    public void SetUp()
    {
        var features = Substitute.For<ILootEditorFeatures>();
        features.SupportedTypes.Returns(new[] { LootSourceType.Creature });
        features.GetTableNameFor(LootSourceType.Creature).Returns(CreatureLoot);
        features.GetConditionSourceTypeFor(LootSourceType.Creature).Returns(1);
        session = Substitute.For<ISessionService>();
        session.Find(default!).ReturnsForAnyArgs((ISolutionItem?)null);
        preferences = Substitute.For<ILootEditorPreferences>();
        parser = new LootQueryParser(features, session, preferences);
        items = new List<LootTemplateSolutionItem>();
        context = Substitute.For<IQueryParsingContext>();
        context.When(x => x.ProduceItem(Arg.Any<ISolutionItem>())).Do(x => items.Add((LootTemplateSolutionItem)x[0]));
    }

    private static WhereCondition Where(params (string column, object value)[] equal) =>
        new(new EqualityWhereCondition(equal.Select(e => e.column).ToArray(), equal.Select(e => (object?)e.value).ToArray(), ""));

    private LootTemplateSolutionItem Finish()
    {
        parser.Finish(context);
        return items.Single();
    }

    [Test]
    public async Task OnlyTheChangedItems()
    {
        Assert.That(await parser.ParseDelete(new DeleteQuery(CreatureLoot, Where(("Entry", 5L), ("Item", 100L))), context), Is.True);
        Assert.That(await parser.ParseInsert(new InsertQuery(CreatureLoot, new[] { "Entry", "Item" }, new[] { new object[] { 5L, 200L } }), context), Is.True);
        Assert.That(Finish().ChangedItems, Is.EqualTo(new long[] { 100, 200 }));
        Assert.That(items[0].LootId, Is.EqualTo(5));
    }

    [Test]
    public async Task DeletedEntryIsTheWholeLoot()
    {
        await parser.ParseDelete(new DeleteQuery(CreatureLoot, Where(("Entry", 5L))), context);
        await parser.ParseInsert(new InsertQuery(CreatureLoot, new[] { "Entry", "Item" }, new[] { new object[] { 5L, 200L } }), context);
        Assert.That(Finish().ChangedItems, Is.Null);
    }

    [Test]
    public async Task ConditionsBelongToTheItem()
    {
        Assert.That(await parser.ParseDelete(new DeleteQuery(Conditions, Where(("SourceTypeOrReferenceId", 1L), ("SourceGroup", 5L), ("SourceEntry", 100L))), context), Is.True);
        Assert.That(await parser.ParseDelete(new DeleteQuery(Conditions, Where(("SourceTypeOrReferenceId", 22L), ("SourceGroup", 5L))), context), Is.False);
        Assert.That(Finish().ChangedItems, Is.EqualTo(new long[] { 100 }));
    }

    [Test]
    public async Task ChangesAreAddedToTheSession()
    {
        session.Find(default!).ReturnsForAnyArgs(new LootTemplateSolutionItem(LootSourceType.Creature, 5, new long[] { 300 }));
        await parser.ParseDelete(new DeleteQuery(CreatureLoot, Where(("Entry", 5L), ("Item", 100L))), context);
        Assert.That(Finish().ChangedItems, Is.EqualTo(new long[] { 100, 300 }));
    }

    [Test]
    public async Task WholeLootWhenSetSo()
    {
        preferences.SessionsHaveWholeLoot.Returns(true);
        await parser.ParseDelete(new DeleteQuery(CreatureLoot, Where(("Entry", 5L), ("Item", 100L))), context);
        Assert.That(Finish().ChangedItems, Is.Null);
    }

    [Test]
    public void SerializesTheItems([Values] bool whole)
    {
        var providers = new LootTemplateSolutionItemProviders(Substitute.For<ILootEditorFeatures>(), null!, null!, null!, null!);
        var item = new LootTemplateSolutionItem(LootSourceType.Reference, 34000, whole ? null : new long[] { 7, 3 });
        Assert.That(providers.TryDeserialize(providers.Serialize(item, false)!, out var read), Is.True);
        Assert.That(read, Is.EqualTo(item));
        Assert.That(((LootTemplateSolutionItem)read!).ChangedItems, Is.EqualTo(item.ChangedItems));
    }
}
