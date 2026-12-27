using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Prism.Ioc;
using WDE.Common;
using WDE.Common.Database;
using WDE.Common.Services;
using WDE.Common.Managers;
using WDE.Common.Solution;
using WDE.Common.Types;
using WDE.Common.Utils;
using WDE.LootEditor.DataLoaders;
using WDE.LootEditor.Editor;
using WDE.LootEditor.Editor.Standalone;
using WDE.LootEditor.Models;
using WDE.LootEditor.QueryGenerator;
using WDE.LootEditor.Solution.PerDatabaseTable;
using WDE.Module.Attributes;
using WDE.SqlQueryGenerator;

namespace WDE.LootEditor.Solution.PerLootTemplate;

[AutoRegister]
public class LootTemplateSolutionItemProviders :
    ISolutionNameProvider<LootTemplateSolutionItem>,
    ISolutionItemIconProvider<LootTemplateSolutionItem>,
    ISolutionItemEditorProvider<LootTemplateSolutionItem>,
    ISolutionItemRemoteCommandProvider<LootTemplateSolutionItem>,
    ISolutionItemSerializer<LootTemplateSolutionItem>,
    ISolutionItemDeserializer<LootTemplateSolutionItem>,
    ISolutionItemSqlProvider<LootTemplateSolutionItem>
{
    private const int SerializationType = 146;

    private readonly ILootEditorFeatures features;
    private readonly ILootLoader loader;
    private readonly ILootQueryGenerator queryGenerator;
    private readonly IDatabaseProvider database;
    private readonly IContainerProvider containerProvider;

    public LootTemplateSolutionItemProviders(ILootEditorFeatures features, ILootLoader loader, ILootQueryGenerator queryGenerator,
        IDatabaseProvider database, IContainerProvider containerProvider)
    {
        this.features = features;
        this.loader = loader;
        this.queryGenerator = queryGenerator;
        this.database = database;
        this.containerProvider = containerProvider;
    }

    public ImageUri GetIcon(LootTemplateSolutionItem icon) => new("Icons/document_loot_big.png");

    public IDocument GetEditor(LootTemplateSolutionItem item)
    {
        var editor = containerProvider.Resolve<StandaloneLootEditorViewModel>((typeof(PerDatabaseTableLootSolutionItem), new PerDatabaseTableLootSolutionItem(item.Type)));
        OpenOwner(editor, item).ListenErrors();
        return editor;
    }

    // the editor opens loot of a creature or an object, not of a loot id
    private async Task OpenOwner(StandaloneLootEditorViewModel editor, LootTemplateSolutionItem item)
    {
        uint? owner = item.Type switch
        {
            LootSourceType.Creature => OwnerOf(await database.GetCreatureLootCrossReference(item.LootId)),
            LootSourceType.Pickpocketing => OwnerOf(await database.GetCreaturePickPocketLootCrossReference(item.LootId)),
            LootSourceType.GameObject => (await database.GetGameObjectLootCrossReference(item.LootId)).FirstOrDefault()?.Entry,
            _ => null
        };
        editor.SolutionEntry = owner ?? item.LootId;
        await editor.LoadLootCommand.ExecuteAsync();
    }

    private static uint? OwnerOf((IReadOnlyList<ICreatureTemplate> templates, IReadOnlyList<ICreatureTemplateDifficulty> difficulties) owners) =>
        owners.templates.FirstOrDefault()?.Entry ?? owners.difficulties.FirstOrDefault()?.Entry;

    public string GetName(LootTemplateSolutionItem item)
    {
        var what = item.ChangedItems is not { } changed ? "" : changed.Count == 1 ? $", item {changed.Min}" : $", {changed.Count} items";
        return $"{item.Type} loot {item.LootId}{what}";
    }

    public IRemoteCommand[] GenerateCommand(LootTemplateSolutionItem item) =>
        new IRemoteCommand[] { new AnonymousRemoteCommand($"reload {features.GetTableNameFor(item.Type)}") };

    public ISmartScriptProjectItem? Serialize(LootTemplateSolutionItem item, bool forMostRecentlyUsed) =>
        new AbstractSmartScriptProjectItem
        {
            Type = SerializationType,
            Value = unchecked((int)item.LootId),
            Value2 = (int)item.Type,
            StringValue = item.ChangedItems == null ? null : string.Join(",", item.ChangedItems)
        };

    public bool TryDeserialize(ISmartScriptProjectItem projectItem, out ISolutionItem? solutionItem)
    {
        solutionItem = null;
        if (projectItem.Type != SerializationType || projectItem.Value2 is not { } type)
            return false;

        List<long>? items = null;
        if (projectItem.StringValue is { } text)
        {
            items = new List<long>();
            foreach (var part in text.Split(',', StringSplitOptions.RemoveEmptyEntries))
            {
                if (!long.TryParse(part, out var number))
                    return false;
                items.Add(number);
            }
        }
        solutionItem = new LootTemplateSolutionItem((LootSourceType)type, unchecked((uint)projectItem.Value), items);
        return true;
    }

    public async Task<IQuery> GenerateSql(LootTemplateSolutionItem item)
    {
        var entry = new LootEntry(item.LootId);
        var rows = await loader.FetchLoot(item.Type, entry);
        var name = await loader.GetLootTemplateName(item.Type, entry);
        return queryGenerator.GenerateQuery(new[]
        {
            new LootGroupModel(item.Type, entry, name?.Name, name?.DontLoadRecursively ?? false, rows.ToArray()) { OnlyItems = item.ChangedItems }
        });
    }
}
