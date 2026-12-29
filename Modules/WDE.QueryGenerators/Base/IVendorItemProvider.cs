using System.Collections.Generic;
using System.Threading.Tasks;
using WDE.Module.Attributes;
using WDE.SqlQueryGenerator;

namespace WDE.QueryGenerators.Base;

/// <summary>Item is a currency when the type is 2. A max count of 0 is without a limit.</summary>
public readonly record struct VendorItemRow(int Item, uint Type, uint ExtendedCost, int Slot, uint MaxCount, uint PlayerCondition, bool IgnoreFiltering, string? Comment = null)
{
    private const uint TypeCurrency = 2;
    /// <summary>In seconds, what most vendors in the databases of all cores have.</summary>
    public const uint UsualRestock = 9000;

    /// <summary>When one more of a limited item comes, in seconds. The cores ignore a limited item without that, and also an unlimited one with it. A currency has none.</summary>
    public uint RestockSeconds => IsLimited ? Restock ?? UsualRestock : 0;
    /// <summary>What is known about the restock, null = nothing.</summary>
    public uint? Restock { get; init; }
    /// <summary>The vendor runs out of it.</summary>
    public bool IsLimited => MaxCount > 0 && Type != TypeCurrency;
}

/// <summary>How vendors have a limited item.</summary>
/// <param name="Item">the entry</param>
/// <param name="MaxCount">how many each of them has at most</param>
/// <param name="RestockSeconds">when one more comes</param>
/// <param name="Vendors">how many vendors have it like that</param>
public readonly record struct VendorStock(int Item, uint MaxCount, uint RestockSeconds, int Vendors);

/// <summary>What vendors sell. Registered only for the cores which have the tables.</summary>
[NonUniqueProvider]
public interface IVendorItemProvider
{
    /// <summary>False: the extended cost is not in the database, the client or the item knows it.</summary>
    bool HasExtendedCost { get; }
    /// <summary>All the creature sells, also through lists shared with others.</summary>
    Task<IReadOnlyList<VendorItemRow>> GetItems(uint entry);
    /// <summary>How the vendors of the database have these items, when the number is limited.</summary>
    Task<IReadOnlyList<VendorStock>> GetStocks(IReadOnlyCollection<int> items);
    /// <summary>Adds the items, the same rows are replaced.</summary>
    IQuery Insert(uint entry, IReadOnlyList<VendorItemRow> items);
}
