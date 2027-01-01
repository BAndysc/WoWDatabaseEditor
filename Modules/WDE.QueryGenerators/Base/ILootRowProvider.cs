using System.Collections.Generic;
using System.Threading.Tasks;
using WDE.Common.Database;
using WDE.Module.Attributes;
using WDE.SqlQueryGenerator;

namespace WDE.QueryGenerators.Base;

/// <summary>Chance in percents.</summary>
public readonly record struct LootRow(int Item, bool IsCurrency, float Chance, bool QuestRequired, uint MinCount, uint MaxCount, string? Comment = null);

/// <summary>How an item is dropped in the whole database.</summary>
/// <param name="Item">the item</param>
/// <param name="Sources">how many have it in their own loot</param>
/// <param name="Chance">in percents, of the middle one of them</param>
/// <param name="Reference">a loot shared by many which has it, too</param>
/// <param name="ForQuest">most of them drop it only for those who have the quest</param>
/// <param name="LootIds">the own loot of those who drop it</param>
public readonly record struct UsualDrop(int Item, int Sources, float Chance, uint? Reference, bool ForQuest, IReadOnlyList<uint> LootIds);

/// <summary>Writes single rows of loot. Registered only for the cores which have the tables.</summary>
[NonUniqueProvider]
public interface ILootRowProvider
{
    bool HasCurrencies { get; }
    /// <summary>False: <see cref="GetQuestItems"/> only knows that a quest wants the item, others may loot it as well.</summary>
    bool KnowsQuestItems { get; }
    /// <summary>The difficulties of a dungeon are rows of the same creature, each with its own loot and money. Other cores have a template for each.</summary>
    bool HasDifficulties { get; }
    /// <summary>True: a loot can't have both an item and a reference with the same number in the item column.</summary>
    bool ReferencesTakeItemNumbers { get; }
    /// <summary>Which of the items are dropped only for those who have the quest. How others drop them tells more.</summary>
    Task<IReadOnlySet<int>> GetQuestItems(IReadOnlyCollection<int> items);
    /// <summary>The items which a creature or an object has only for those with the quest: the client was told so. Empty when the core has no list of them.</summary>
    Task<IReadOnlySet<int>> GetQuestItemsOf(LootSourceType type, uint entry);
    /// <summary>How others drop the items, without the ones nobody drops.</summary>
    Task<IReadOnlyList<UsualDrop>> GetUsualDrops(LootSourceType type, IReadOnlyCollection<int> items);
    /// <summary>Adds rows, the same ones are replaced. Only for creature, skinning, pickpocketing and gameobject.</summary>
    IQuery Insert(LootSourceType type, uint lootId, IReadOnlyList<LootRow> rows);
    /// <summary>Gives a creature which has no loot of this type a loot id.</summary>
    /// <param name="type">of the loot</param>
    /// <param name="entry">of the creature</param>
    /// <param name="lootId">the new one</param>
    /// <param name="difficulty">only in this one, when the core has rows for each. null = in all of them</param>
    IQuery SetCreatureLootId(LootSourceType type, uint entry, uint lootId, uint? difficulty = null);
    /// <summary>The most copper a creature can have in the difficulty (null = in all of them), 0 = it has no money.</summary>
    Task<uint> GetMaxMoney(uint entry, uint? difficulty = null);
    IQuery SetMoney(uint entry, uint min, uint max, uint? difficulty = null);
}
