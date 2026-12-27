using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using WDE.Common.Database;
using WDE.Module.Attributes;
using WDE.QueryGenerators.Base;
using WDE.SqlQueryGenerator;

namespace WDE.QueryGenerators.Generators;

internal abstract class BaseVendorItemProvider : IVendorItemProvider
{
    protected static readonly DatabaseTable Table = DatabaseTable.WorldTable("npc_vendor");

    private readonly IMySqlExecutor executor;

    protected BaseVendorItemProvider(IMySqlExecutor executor)
    {
        this.executor = executor;
    }

    public virtual bool HasExtendedCost => true;
    protected virtual bool HasType => false;

    public abstract Task<IReadOnlyList<VendorItemRow>> GetItems(uint entry);
    protected abstract object Convert(uint entry, VendorItemRow item);

    public IQuery Insert(uint entry, IReadOnlyList<VendorItemRow> items)
    {
        var transaction = Queries.BeginTransaction(DataDatabaseType.World);
        transaction.Table(Table).BulkInsert(items.Select(i => Convert(entry, i)), QueryInsertMode.InsertIgnore);
        return transaction.Close();
    }

    protected async Task<List<VendorItemRow>> Select(string table, uint entry)
    {
        var rows = await executor.ExecuteSelectSql($"SELECT `item`, `slot`, `maxcount`{(HasExtendedCost ? ", `ExtendedCost`" : "")}{(HasType ? ", `type`" : "")} FROM `{table}` WHERE `entry` = {entry}");
        var result = new List<VendorItemRow>(rows.Rows);
        foreach (var row in rows)
            result.Add(new VendorItemRow(System.Convert.ToInt32(rows.Value(row, 0)), HasType ? System.Convert.ToUInt32(rows.Value(row, 4)) : 1,
                HasExtendedCost ? System.Convert.ToUInt32(rows.Value(row, 3)) : 0, System.Convert.ToInt32(rows.Value(row, 1)),
                System.Convert.ToUInt32(rows.Value(row, 2)), 0, false));
        return result;
    }

    protected async Task<uint> SelectId(string query)
    {
        var rows = await executor.ExecuteSelectSql(query);
        return rows.Rows == 0 || rows.IsNull(0, 0) ? 0 : System.Convert.ToUInt32(rows.Value(0, 0));
    }
}

[AutoRegister]
[SingleInstance]
[RequiresCore("TrinityWrath", "Azeroth")]
internal class TrinityVendorItemProvider : BaseVendorItemProvider
{
    public TrinityVendorItemProvider(IMySqlExecutor executor) : base(executor) { }

    public override async Task<IReadOnlyList<VendorItemRow>> GetItems(uint entry)
    {
        var result = new List<VendorItemRow>();
        var lists = new List<uint> { entry };
        for (int i = 0; i < lists.Count; ++i)
            foreach (var item in await Select(Table.Table, lists[i]))
            {
                // a negative item: everything of another vendor
                if (item.Item >= 0)
                    result.Add(item);
                else if (!lists.Contains((uint)-item.Item))
                    lists.Add((uint)-item.Item);
            }
        return result;
    }

    protected override object Convert(uint entry, VendorItemRow item) => new
    {
        entry, slot = item.Slot, item = item.Item, maxcount = item.MaxCount, incrtime = 0, item.ExtendedCost, __comment = item.Comment
    };
}

[AutoRegister]
[SingleInstance]
[RequiresCore("TrinityCata")]
internal class TrinityCataVendorItemProvider : TrinityVendorItemProvider
{
    public TrinityCataVendorItemProvider(IMySqlExecutor executor) : base(executor) { }

    protected override bool HasType => true;

    protected override object Convert(uint entry, VendorItemRow item) => new
    {
        entry, slot = item.Slot, item = item.Item, maxcount = item.MaxCount, incrtime = 0, item.ExtendedCost, type = item.Type,
        PlayerConditionID = item.PlayerCondition, __comment = item.Comment
    };
}

[AutoRegister]
[SingleInstance]
[RequiresCore("TrinityMaster")]
internal class TrinityMasterVendorItemProvider : TrinityVendorItemProvider
{
    public TrinityMasterVendorItemProvider(IMySqlExecutor executor) : base(executor) { }

    protected override bool HasType => true;

    protected override object Convert(uint entry, VendorItemRow item) => new
    {
        entry, slot = item.Slot, item = item.Item, maxcount = item.MaxCount, incrtime = 0, item.ExtendedCost, type = item.Type,
        PlayerConditionID = item.PlayerCondition, IgnoreFiltering = item.IgnoreFiltering, __comment = item.Comment
    };
}

[AutoRegister]
[SingleInstance]
[RequiresCore("CMaNGOS-WoTLK", "CMaNGOS-TBC")]
internal class MangosVendorItemProvider : BaseVendorItemProvider
{
    public MangosVendorItemProvider(IMySqlExecutor executor) : base(executor) { }

    public override async Task<IReadOnlyList<VendorItemRow>> GetItems(uint entry)
    {
        var result = await Select(Table.Table, entry);
        var template = await SelectId($"SELECT `VendorTemplateId` FROM `creature_template` WHERE `Entry` = {entry}");
        if (template != 0)
            result.AddRange(await Select("npc_vendor_template", template));
        return result;
    }

    protected override object Convert(uint entry, VendorItemRow item) => new
    {
        entry, item = item.Item, maxcount = Math.Min(item.MaxCount, byte.MaxValue), incrtime = 0, slot = item.Slot, item.ExtendedCost, comments = item.Comment ?? ""
    };
}

[AutoRegister]
[SingleInstance]
[RequiresCore("CMaNGOS-Classic")]
internal class MangosClassicVendorItemProvider : MangosVendorItemProvider
{
    public MangosClassicVendorItemProvider(IMySqlExecutor executor) : base(executor) { }

    public override bool HasExtendedCost => false;

    protected override object Convert(uint entry, VendorItemRow item) => new
    {
        entry, item = item.Item, maxcount = Math.Min(item.MaxCount, byte.MaxValue), incrtime = 0, slot = item.Slot, comments = item.Comment ?? ""
    };
}
