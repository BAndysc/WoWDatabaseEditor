using System.Collections.Generic;
using System.Threading.Tasks;
using WDE.Module.Attributes;
using WDE.SqlQueryGenerator;

namespace WDE.QueryGenerators.Base;

/// <summary>Item is a currency when the type is 2. A max count of 0 is without a limit.</summary>
public readonly record struct VendorItemRow(int Item, uint Type, uint ExtendedCost, int Slot, uint MaxCount, uint PlayerCondition, bool IgnoreFiltering, string? Comment = null);

/// <summary>What vendors sell. Registered only for the cores which have the tables.</summary>
[NonUniqueProvider]
public interface IVendorItemProvider
{
    /// <summary>False: the extended cost is not in the database, the client or the item knows it.</summary>
    bool HasExtendedCost { get; }
    /// <summary>All the creature sells, also through lists shared with others.</summary>
    Task<IReadOnlyList<VendorItemRow>> GetItems(uint entry);
    /// <summary>Adds the items, rows which exist are left as they are.</summary>
    IQuery Insert(uint entry, IReadOnlyList<VendorItemRow> items);
}
