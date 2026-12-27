using System;
using System.Collections.Generic;
using System.Linq;
using WDE.Common.CoreVersion;
using WDE.Common.Database;
using WDE.LootEditor.Editor;
using WDE.LootEditor.Models;
using WDE.LootEditor.Utils;
using WDE.Module.Attributes;
using WDE.SqlQueryGenerator;

namespace WDE.LootEditor.QueryGenerator;

public abstract class BaseTrinityLootQueryGenerator : ILootQueryGenerator
{
    private readonly IConditionQueryGenerator conditionQueryGenerator;
    private readonly ICurrentCoreVersion currentCoreVersion;
    private readonly ILootEditorFeatures editorFeatures;

    public BaseTrinityLootQueryGenerator(IConditionQueryGenerator conditionQueryGenerator,
        ICurrentCoreVersion currentCoreVersion,
        ILootEditorFeatures editorFeatures)
    {
        this.conditionQueryGenerator = conditionQueryGenerator;
        this.currentCoreVersion = currentCoreVersion;
        this.editorFeatures = editorFeatures;
    }
    
    public IQuery GenerateQuery(IReadOnlyList<LootGroupModel> models)
    {
        var transaction = Queries.BeginTransaction(DataDatabaseType.World);

        foreach (var group in models)
        {
            var type = group.Type;
            var conditionSourceType = editorFeatures.GetConditionSourceTypeFor(type);
            var tableName = editorFeatures.GetTableNameFor(type);
            var entry = (uint)group.Entry;
            
            var items = group.Items;
            if (group.OnlyItems is { } only)
            {
                items = items.Where(x => only.Contains(GetItemKey(x.Loot))).ToArray();
                if (only.Count == 0)
                    continue;

                transaction.Table(tableName)
                    .Where(row => row.Column<uint>("Entry") == entry)
                    .WhereIn("Item", only.Order())
                    .Delete();
                foreach (var item in only.Order())
                    transaction.Add(conditionQueryGenerator.BuildDeleteQuery(new IDatabaseProvider.ConditionKey(conditionSourceType, (int)entry, (int)item, null)));
            }
            else
            {
                transaction.Table(tableName)
                    .Where(row => row.Column<uint>("Entry") == entry)
                    .Delete();
                transaction.Add(conditionQueryGenerator.BuildDeleteQuery(new IDatabaseProvider.ConditionKey(conditionSourceType, (int)entry, null, null)));
            }

            transaction.Table(tableName)
                .BulkInsert(items.Select(CreateDatabaseObjectRow));

            var conditions = items.SelectMany(g => g.Conditions
                    .Select(c => new AbstractConditionLine(conditionSourceType, (int)entry, (int)GetItemKey(g.Loot), 0, c)))
                .ToList();
            transaction.Add(conditionQueryGenerator.BuildInsertQuery(conditions));
            transaction.BlankLine();
        }

        return transaction.Close();
    }

    protected abstract object CreateDatabaseObjectRow(LootModel x);

    public virtual long GetItemKey(ILootEntry loot) => loot.GetItemColumn();

    public IQuery GenerateUpdateLootIds(LootSourceType sourceType, uint solutionEntry, uint difficultyId, IReadOnlyList<LootEntry> rootLootEntries)
    {
        if (sourceType.SolutionEntryIsLootEntry() || !sourceType.CanUpdateSourceLootEntry())
            return Queries.Empty(DataDatabaseType.World);

        if (rootLootEntries.Count > editorFeatures.GetMaxLootEntryForType(sourceType, difficultyId))
            throw new Exception($"Too many root loot entries for {sourceType} (max {editorFeatures.GetMaxLootEntryForType(sourceType, difficultyId)})");

        var lootId = rootLootEntries.Count > 0 ? (uint)rootLootEntries[0] : 0;

        switch (sourceType)
        {
            case LootSourceType.Creature:
                return UpdateCreature(solutionEntry, difficultyId, "lootid", "LootID", lootId);
            case LootSourceType.GameObject:
                return Queries.Table(DatabaseTable.WorldTable("gameobject_template"))
                    .Where(row => row.Column<uint>("entry") == solutionEntry)
                    .Set("data1", lootId)
                    .Update();
            case LootSourceType.Skinning:
                return UpdateCreature(solutionEntry, difficultyId, "skinloot", "SkinLootID", lootId);
            case LootSourceType.Pickpocketing:
                return UpdateCreature(solutionEntry, difficultyId, "pickpocketloot", "PickPocketLootID", lootId);
            default:
                throw new ArgumentOutOfRangeException(nameof(sourceType), sourceType, null);
        }
    }

    protected virtual IQuery UpdateCreature(uint entry, uint difficultyId, string templateColumn, string difficultyColumn, uint lootId)
    {
        if (difficultyId != 0)
            return UpdateCreatureDifficulty(entry, difficultyId, difficultyColumn, lootId);

        return Queries.Table(DatabaseTable.WorldTable("creature_template"))
            .Where(row => row.Column<uint>("entry") == entry)
            .Set(templateColumn, lootId)
            .Update();
    }

    protected static IQuery UpdateCreatureDifficulty(uint entry, uint difficultyId, string column, uint lootId) =>
        Queries.Table(DatabaseTable.WorldTable("creature_template_difficulty"))
            .Where(row => row.Column<uint>("Entry") == entry &&
                          row.Column<uint>("DifficultyID") == difficultyId)
            .Set(column, lootId)
            .Update();
}

[RequiresCore("TrinityWrath", "Azeroth")]
[AutoRegister]
[SingleInstance]
public class TrinityLootQueryGenerator : BaseTrinityLootQueryGenerator
{
    public TrinityLootQueryGenerator(IConditionQueryGenerator conditionQueryGenerator, ICurrentCoreVersion currentCoreVersion, ILootEditorFeatures editorFeatures) : base(conditionQueryGenerator, currentCoreVersion, editorFeatures)
    {
    }

    protected override object CreateDatabaseObjectRow(LootModel x)
    {
        return new
        {
            Entry = x.Loot.Entry,
            Item = GetItemKey(x.Loot),
            Reference = x.Loot.ReferenceIsNegative ? -(long)x.Loot.Reference : x.Loot.Reference,
            Chance = x.Loot.Chance,
            QuestRequired = x.Loot.QuestRequired,
            LootMode = x.Loot.LootMode,
            GroupId = x.Loot.GroupId,
            MinCount = x.Loot.MinCount,
            MaxCount = x.Loot.MaxCount,
            Comment = x.Loot.Comment
        };
    }
}

[RequiresCore("TrinityMaster")]
[AutoRegister]
[SingleInstance]
public class TrinityMasterLootQueryGenerator : BaseTrinityLootQueryGenerator
{
    public TrinityMasterLootQueryGenerator(IConditionQueryGenerator conditionQueryGenerator, ICurrentCoreVersion currentCoreVersion, ILootEditorFeatures editorFeatures) : base(conditionQueryGenerator, currentCoreVersion, editorFeatures)
    {
    }

    public override long GetItemKey(ILootEntry loot) => loot.IsReference() ? loot.Reference : loot.ItemOrCurrencyId;

    // creature_template has no loot columns here
    protected override IQuery UpdateCreature(uint entry, uint difficultyId, string templateColumn, string difficultyColumn, uint lootId)
    {
        var transaction = Queries.BeginTransaction(DataDatabaseType.World);
        // a creature without the default difficulty is the same as one with the default values
        if (difficultyId == 0)
            transaction.Table(DatabaseTable.WorldTable("creature_template_difficulty"))
                .InsertIgnore(new { Entry = entry, DifficultyID = difficultyId });
        transaction.Add(UpdateCreatureDifficulty(entry, difficultyId, difficultyColumn, lootId));
        return transaction.Close();
    }

    protected override object CreateDatabaseObjectRow(LootModel x)
    {
        return new
        {
            Entry = x.Loot.Entry,
            Item = GetItemKey(x.Loot),
            ItemType = (int)x.Loot.LootType,
            Chance = x.Loot.Chance,
            QuestRequired = x.Loot.QuestRequired,
            LootMode = x.Loot.LootMode,
            GroupId = x.Loot.GroupId,
            MinCount = x.Loot.MinCount,
            MaxCount = x.Loot.MaxCount,
            Comment = x.Loot.Comment
        };
    }
}

[RequiresCore("TrinityCata")]
[AutoRegister]
[SingleInstance]
public class TrinityCataLootQueryGenerator : BaseTrinityLootQueryGenerator
{
    public TrinityCataLootQueryGenerator(IConditionQueryGenerator conditionQueryGenerator, ICurrentCoreVersion currentCoreVersion, ILootEditorFeatures editorFeatures) : base(conditionQueryGenerator, currentCoreVersion, editorFeatures)
    {
    }

    protected override object CreateDatabaseObjectRow(LootModel x)
    {
        return new
        {
            Entry = x.Loot.Entry,
            Item = GetItemKey(x.Loot),
            IsCurrency = x.Loot.ItemOrCurrencyId < 0,
            Reference = x.Loot.ReferenceIsNegative ? -(long)x.Loot.Reference : x.Loot.Reference,
            Chance = x.Loot.Chance,
            QuestRequired = x.Loot.QuestRequired,
            LootMode = x.Loot.LootMode,
            GroupId = x.Loot.GroupId,
            MinCount = x.Loot.MinCount,
            MaxCount = x.Loot.MaxCount,
            Comment = x.Loot.Comment
        };
    }
}