using System.Collections.Generic;
using WDE.Common.Database;
using WDE.LootEditor.Models;
using WDE.Module.Attributes;
using WDE.SqlQueryGenerator;

namespace WDE.LootEditor.QueryGenerator;

/// <summary>For cores without a loot editor, and when no core is chosen yet: the first time wizard has to start without one.</summary>
[FallbackAutoRegister]
public class NullLootQueryGenerator : ILootQueryGenerator
{
    public IQuery GenerateUpdateLootIds(LootSourceType sourceType, uint solutionEntry, uint difficultyId, IReadOnlyList<LootEntry> rootLootEntries) => Queries.Empty(DataDatabaseType.World);

    public IQuery GenerateQuery(IReadOnlyList<LootGroupModel> models) => Queries.Empty(DataDatabaseType.World);

    public long GetItemKey(ILootEntry loot) => loot.ItemOrCurrencyId;
}
