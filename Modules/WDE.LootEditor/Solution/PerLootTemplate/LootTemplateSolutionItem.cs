using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using Newtonsoft.Json;
using WDE.Common;
using WDE.Common.Database;

namespace WDE.LootEditor.Solution.PerLootTemplate;

/// <summary>
/// One loot (table + loot id) in a session. It has only the numbers of the changed items, not the rows: the SQL is made
/// of what is in the database then. An item removed since is in the SQL as a DELETE without an INSERT.
/// </summary>
public class LootTemplateSolutionItem : ISolutionItem, IEquatable<LootTemplateSolutionItem>
{
    public LootTemplateSolutionItem(LootSourceType type, uint lootId, IEnumerable<long>? changedItems)
    {
        Type = type;
        LootId = lootId;
        ChangedItems = changedItems == null ? null : new SortedSet<long>(changedItems);
    }

    public LootSourceType Type { get; }

    public uint LootId { get; }

    /// <summary>Null: the whole loot is replaced.</summary>
    public SortedSet<long>? ChangedItems { get; }

    [JsonIgnore] public bool IsContainer => false;
    [JsonIgnore] public ObservableCollection<ISolutionItem>? Items => null;
    [JsonIgnore] public string? ExtraId => LootId.ToString();
    [JsonIgnore] public bool IsExportable => true;

    public ISolutionItem Clone() => new LootTemplateSolutionItem(Type, LootId, ChangedItems);

    /// <summary>The changes of both.</summary>
    public LootTemplateSolutionItem Merge(LootTemplateSolutionItem? other) =>
        other == null ? this : new LootTemplateSolutionItem(Type, LootId, ChangedItems == null || other.ChangedItems == null ? null : ChangedItems.Union(other.ChangedItems));

    public bool Equals(LootTemplateSolutionItem? other) => other != null && other.Type == Type && other.LootId == LootId;

    public override bool Equals(object? obj) => Equals(obj as LootTemplateSolutionItem);

    public override int GetHashCode() => HashCode.Combine((int)Type, LootId);
}
