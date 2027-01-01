using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using WDE.Common.Database;
using WDE.Module.Attributes;
using WDE.QueryGenerators.Base;
using WDE.SqlQueryGenerator;

namespace WDE.QueryGenerators.Generators;

internal abstract class BaseLootRowProvider : ILootRowProvider
{
    private readonly IMySqlExecutor executor;

    protected BaseLootRowProvider(IMySqlExecutor executor)
    {
        this.executor = executor;
    }

    public virtual bool HasCurrencies => false;
    public virtual bool KnowsQuestItems => true;
    public virtual bool ReferencesTakeItemNumbers => false;
    public bool HasDifficulties => DifficultyColumn != null;
    /// <summary>The column of <see cref="CreatureTable"/>, null = it has none.</summary>
    protected virtual string? DifficultyColumn => null;

    protected abstract object Convert(uint lootId, LootRow row);
    protected virtual string[] RowKey => ["Entry", "Reference", "Item"];
    protected abstract string LootIdColumn(LootSourceType type);

    // an item which starts a quest is of the same class, but everybody gets it
    protected virtual string QuestItemsQuery(string items) => $"SELECT `entry` FROM `item_template` WHERE `entry` IN ({items}) AND `class` = 12 AND `startquest` = 0";

    private static DatabaseTable TableOf(LootSourceType type) => DatabaseTable.WorldTable(type switch
    {
        LootSourceType.Creature => "creature_loot_template",
        LootSourceType.GameObject => "gameobject_loot_template",
        LootSourceType.Skinning => "skinning_loot_template",
        LootSourceType.Pickpocketing => "pickpocketing_loot_template",
        _ => throw new ArgumentOutOfRangeException(nameof(type), type, null)
    });

    public async Task<IReadOnlySet<int>> GetQuestItems(IReadOnlyCollection<int> items)
    {
        return items.Count == 0 ? new HashSet<int>() : await SelectItems(QuestItemsQuery(string.Join(", ", items)));
    }

    protected virtual bool HasQuestItemLists => true;

    public async Task<IReadOnlySet<int>> GetQuestItemsOf(LootSourceType type, uint entry) => (HasQuestItemLists, type) switch
    {
        (true, LootSourceType.Creature) => await SelectItems($"SELECT `ItemId` FROM `creature_questitem` WHERE `CreatureEntry` = {entry}"),
        (true, LootSourceType.GameObject) => await SelectItems($"SELECT `ItemId` FROM `gameobject_questitem` WHERE `GameObjectEntry` = {entry}"),
        _ => new HashSet<int>()
    };

    private async Task<IReadOnlySet<int>> SelectItems(string query)
    {
        var result = new HashSet<int>();
        var rows = await executor.ExecuteSelectSql(query);
        foreach (var row in rows)
            result.Add(System.Convert.ToInt32(rows.Value(row, 0)));
        return result;
    }

    private const string ReferenceTable = "reference_loot_template";

    /// <summary>The columns of a loot row, and the conditions that it is an item and not a reference or a currency, and that only those with the quest get it.</summary>
    protected readonly record struct DropColumns(string Item, string Chance, string IsItem, string IsForQuest);
    protected virtual DropColumns Drops => new("Item", "Chance", "`Reference` = 0", "`QuestRequired` <> 0");

    /// <param name="Id">the first one with the item</param>
    /// <param name="ForQuest">all of them drop it only for a quest</param>
    private readonly record struct SharedDrop(uint Id, bool ForQuest);

    public async Task<IReadOnlyList<UsualDrop>> GetUsualDrops(LootSourceType type, IReadOnlyCollection<int> items)
    {
        if (items.Count == 0)
            return [];
        var where = $"`{Drops.Item}` IN ({string.Join(", ", items)}) AND {Drops.IsItem}";
        var chances = new Dictionary<int, List<float>>();
        var forQuest = new Dictionary<int, int>();
        var lootIds = new Dictionary<int, List<uint>>();
        // 0 = an equal part of its group: that says nothing about others
        var rows = await executor.ExecuteSelectSql($"SELECT `{Drops.Item}`, ABS(`{Drops.Chance}`), {Drops.IsForQuest}, `entry` FROM `{TableOf(type).Table}` WHERE {where} AND `{Drops.Chance}` <> 0");
        foreach (var row in rows)
        {
            var item = System.Convert.ToInt32(rows.Value(row, 0));
            if (!chances.TryGetValue(item, out var ofItem))
                (chances[item], lootIds[item]) = (ofItem = [], []);
            lootIds[item].Add(System.Convert.ToUInt32(rows.Value(row, 3)));
            ofItem.Add(System.Convert.ToSingle(rows.Value(row, 1)));
            if (System.Convert.ToBoolean(rows.Value(row, 2)))
                forQuest[item] = forQuest.GetValueOrDefault(item) + 1;
        }
        var references = new Dictionary<int, SharedDrop>();
        rows = await executor.ExecuteSelectSql($"SELECT `{Drops.Item}`, MIN(`entry`), MIN({Drops.IsForQuest}) FROM `{ReferenceTable}` WHERE {where} GROUP BY `{Drops.Item}`");
        foreach (var row in rows)
            references[System.Convert.ToInt32(rows.Value(row, 0))] = new SharedDrop(System.Convert.ToUInt32(rows.Value(row, 1)), System.Convert.ToBoolean(rows.Value(row, 2)));

        var result = new List<UsualDrop>();
        foreach (var item in chances.Keys.Union(references.Keys))
        {
            var ofItem = chances.GetValueOrDefault(item) ?? [];
            ofItem.Sort();
            SharedDrop? shared = references.TryGetValue(item, out var reference) ? reference : null;
            var isForQuest = ofItem.Count == 0 ? shared is { ForQuest: true } : forQuest.GetValueOrDefault(item) * 2 > ofItem.Count;
            result.Add(new UsualDrop(item, ofItem.Count, ofItem.Count == 0 ? 0 : ofItem[ofItem.Count / 2], shared?.Id, isForQuest, lootIds.TryGetValue(item, out var ids) ? ids : []));
        }
        return result;
    }

    public IQuery Insert(LootSourceType type, uint lootId, IReadOnlyList<LootRow> rows)
    {
        var transaction = Queries.BeginTransaction(DataDatabaseType.World);
        var inserted = rows.Select(r => Convert(lootId, r)).ToList();
        foreach (var where in transaction.Table(TableOf(type)).WhereRows(inserted, RowKey))
            where.Delete();
        transaction.Table(TableOf(type)).BulkInsert(inserted);
        return transaction.Close();
    }

    public async Task<uint> GetMaxMoney(uint entry, uint? difficulty)
    {
        var ofDifficulty = difficulty is { } id && DifficultyColumn is { } column ? $" AND `{column}` = {id}" : "";
        var rows = await executor.ExecuteSelectSql($"SELECT MAX(`{MoneyColumns.Max}`) FROM `{CreatureTable.Table}` WHERE `entry` = {entry}{ofDifficulty}");
        return rows.Rows == 0 || rows.IsNull(0, 0) ? 0 : System.Convert.ToUInt32(rows.Value(0, 0));
    }

    private IWhere RowsOf(uint entry, uint? difficulty)
    {
        var rows = Queries.Table(CreatureTable).Where(row => row.Column<uint>("entry") == entry);
        return difficulty is { } id && DifficultyColumn is { } column ? rows.Where(row => row.Column<uint>(column) == id) : rows;
    }

    public IQuery SetMoney(uint entry, uint min, uint max, uint? difficulty) =>
        WithRow(entry, difficulty, RowsOf(entry, difficulty)
            .Set(MoneyColumns.Min, min)
            .Set(MoneyColumns.Max, max)
            .Update());

    /// <summary>The update, after a query which makes the row when it can be missing.</summary>
    protected virtual IQuery WithRow(uint entry, uint? difficulty, IQuery update) => update;

    /// <summary>The table with the loot ids and with the money. Trinity master has a row per difficulty there.</summary>
    protected virtual DatabaseTable CreatureTable => DatabaseTable.WorldTable("creature_template");
    protected virtual (string Min, string Max) MoneyColumns => ("mingold", "maxgold");

    public IQuery SetCreatureLootId(LootSourceType type, uint entry, uint lootId, uint? difficulty) =>
        WithRow(entry, difficulty, RowsOf(entry, difficulty)
            .Set(LootIdColumn(type), lootId)
            .Update());
}

[AutoRegister]
[SingleInstance]
[RequiresCore("TrinityWrath", "Azeroth")]
internal class TrinityLootRowProvider : BaseLootRowProvider
{
    public TrinityLootRowProvider(IMySqlExecutor executor) : base(executor) { }

    protected override string LootIdColumn(LootSourceType type) => type switch
    {
        LootSourceType.Creature => "lootid",
        LootSourceType.Skinning => "skinloot",
        LootSourceType.Pickpocketing => "pickpocketloot",
        _ => throw new ArgumentOutOfRangeException(nameof(type), type, null)
    };

    protected override object Convert(uint lootId, LootRow row) => new
    {
        Entry = lootId, Item = row.Item, Reference = 0, row.Chance, row.QuestRequired, LootMode = 1, GroupId = 0, row.MinCount, row.MaxCount, row.Comment
    };
}

[AutoRegister]
[SingleInstance]
[RequiresCore("TrinityCata")]
internal class TrinityCataLootRowProvider : TrinityLootRowProvider
{
    public TrinityCataLootRowProvider(IMySqlExecutor executor) : base(executor) { }

    public override bool HasCurrencies => true;
    public override bool KnowsQuestItems => false;
    protected override DropColumns Drops => base.Drops with { IsItem = "`Reference` = 0 AND `IsCurrency` = 0" };

    protected override string QuestItemsQuery(string items) =>
        string.Join(" UNION ", Enumerable.Range(1, 6).Select(i => $"SELECT `RequiredItemId{i}` FROM `quest_template` WHERE `RequiredItemId{i}` IN ({items})"));

    protected override object Convert(uint lootId, LootRow row) => new
    {
        Entry = lootId, Item = row.Item, Reference = 0, row.Chance, row.QuestRequired, row.IsCurrency, LootMode = 1, GroupId = 0, row.MinCount, row.MaxCount, row.Comment
    };
}

[AutoRegister]
[SingleInstance]
[RequiresCore("TrinityMaster")]
internal class TrinityMasterLootRowProvider : BaseLootRowProvider
{
    private const int ItemTypeItem = 0;
    private const int ItemTypeCurrency = 2;

    public TrinityMasterLootRowProvider(IMySqlExecutor executor) : base(executor) { }

    public override bool HasCurrencies => true;
    public override bool KnowsQuestItems => false;

    protected override string QuestItemsQuery(string items) => $"SELECT DISTINCT `ObjectID` FROM `quest_objectives` WHERE `Type` = 1 AND `ObjectID` IN ({items})";

    protected override string LootIdColumn(LootSourceType type) => type switch
    {
        LootSourceType.Creature => "LootID",
        LootSourceType.Skinning => "SkinLootID",
        LootSourceType.Pickpocketing => "PickPocketLootID",
        _ => throw new ArgumentOutOfRangeException(nameof(type), type, null)
    };

    protected override string[] RowKey => ["Entry", "ItemType", "Item"];
    protected override DropColumns Drops => new("Item", "Chance", $"`ItemType` = {ItemTypeItem}", "`QuestRequired` <> 0");

    protected override DatabaseTable CreatureTable => DatabaseTable.WorldTable("creature_template_difficulty");
    protected override string DifficultyColumn => "DifficultyID";
    protected override (string Min, string Max) MoneyColumns => ("GoldMin", "GoldMax");

    // a creature without a row is the same as a row with the default values
    protected override IQuery WithRow(uint entry, uint? difficulty, IQuery update)
    {
        var transaction = Queries.BeginTransaction(DataDatabaseType.World);
        transaction.Table(CreatureTable).InsertIgnore(new { Entry = entry, DifficultyID = difficulty ?? 0 });
        transaction.Add(update);
        return transaction.Close();
    }

    protected override object Convert(uint lootId, LootRow row) => new
    {
        Entry = lootId, ItemType = row.IsCurrency ? ItemTypeCurrency : ItemTypeItem, Item = row.Item, row.Chance, row.QuestRequired, LootMode = 1, GroupId = 0,
        row.MinCount, row.MaxCount, row.Comment
    };
}

[AutoRegister]
[SingleInstance]
[RequiresCore("CMaNGOS-WoTLK", "CMaNGOS-TBC", "CMaNGOS-Classic")]
internal class MangosLootRowProvider : BaseLootRowProvider
{
    public MangosLootRowProvider(IMySqlExecutor executor) : base(executor) { }

    protected override (string Min, string Max) MoneyColumns => ("MinLootGold", "MaxLootGold");
    protected override string[] RowKey => ["entry", "item"];
    protected override DropColumns Drops => new("item", "ChanceOrQuestChance", "`mincountOrRef` > 0", "`ChanceOrQuestChance` < 0");
    public override bool ReferencesTakeItemNumbers => true;
    protected override bool HasQuestItemLists => false;

    protected override string LootIdColumn(LootSourceType type) => type switch
    {
        LootSourceType.Creature => "LootId",
        LootSourceType.Skinning => "SkinningLootId",
        LootSourceType.Pickpocketing => "PickpocketLootId",
        _ => throw new ArgumentOutOfRangeException(nameof(type), type, null)
    };

    protected override object Convert(uint lootId, LootRow row) => new
    {
        entry = lootId, item = row.Item, ChanceOrQuestChance = row.QuestRequired ? -row.Chance : row.Chance, groupid = 0, mincountOrRef = row.MinCount,
        maxcount = row.MaxCount, condition_id = 0, comments = row.Comment ?? ""
    };
}
