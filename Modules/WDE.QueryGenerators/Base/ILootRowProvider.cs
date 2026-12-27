using System.Collections.Generic;
using System.Threading.Tasks;
using WDE.Common.Database;
using WDE.Module.Attributes;
using WDE.SqlQueryGenerator;

namespace WDE.QueryGenerators.Base;

/// <summary>Chance in percents.</summary>
public readonly record struct LootRow(int Item, bool IsCurrency, float Chance, bool QuestRequired, uint MinCount, uint MaxCount, string? Comment = null);

/// <summary>Writes single rows of loot. Registered only for the cores which have the tables.</summary>
[NonUniqueProvider]
public interface ILootRowProvider
{
    bool HasCurrencies { get; }
    /// <summary>False: <see cref="GetQuestItems"/> only knows that a quest wants the item, others may loot it as well.</summary>
    bool KnowsQuestItems { get; }
    /// <summary>True: a loot can't have both an item and a reference with the same number in the item column.</summary>
    bool ReferencesTakeItemNumbers { get; }
    /// <summary>Which of the items are dropped only for those who have the quest.</summary>
    Task<IReadOnlySet<int>> GetQuestItems(IReadOnlyCollection<int> items);
    /// <summary>Adds rows, the same ones are replaced. Only for creature, skinning, pickpocketing and gameobject.</summary>
    IQuery Insert(LootSourceType type, uint lootId, IReadOnlyList<LootRow> rows);
    /// <summary>Gives a creature which has no loot of this type a loot id.</summary>
    IQuery SetCreatureLootId(LootSourceType type, uint entry, uint lootId);
    /// <summary>The most copper a creature can have, 0 = it has no money.</summary>
    Task<uint> GetMaxMoney(uint entry);
    IQuery SetMoney(uint entry, uint min, uint max);
}
