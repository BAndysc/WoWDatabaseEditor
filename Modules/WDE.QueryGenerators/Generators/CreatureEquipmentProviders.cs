using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using WDE.Common.Database;
using WDE.Module.Attributes;
using WDE.QueryGenerators.Base;
using WDE.SqlQueryGenerator;

namespace WDE.QueryGenerators.Generators;

/// <summary>Sets of a creature are numbered from 1, summons have the first.</summary>
internal abstract class BaseTrinityCreatureEquipmentProvider : ICreatureEquipmentProvider
{
    private static readonly DatabaseTable Table = DatabaseTable.WorldTable("creature_equip_template");

    private readonly IMySqlExecutor executor;

    protected BaseTrinityCreatureEquipmentProvider(IMySqlExecutor executor)
    {
        this.executor = executor;
    }

    public bool HasManySets => true;
    public abstract bool SpawnsNameTheirSet { get; }

    public async Task<IReadOnlyList<(uint Id, EquipmentItems Items)>> GetSets(uint entry)
    {
        var rows = await executor.ExecuteSelectSql($"SELECT `ID`, `ItemID1`, `ItemID2`, `ItemID3` FROM `creature_equip_template` WHERE `CreatureID` = {entry} ORDER BY `ID`");
        return rows.Select(row => (Convert.ToUInt32(rows.Value(row, 0)),
            new EquipmentItems(Convert.ToUInt32(rows.Value(row, 1)), Convert.ToUInt32(rows.Value(row, 2)), Convert.ToUInt32(rows.Value(row, 3))))).ToList();
    }

    public async Task<IQuery> Add(uint entry, IReadOnlyList<EquipmentItems> sets, bool forSpawns, string? comment)
    {
        var known = await GetSets(entry);
        uint next = known.Count == 0 ? 1 : known[^1].Id + 1;
        var transaction = Queries.BeginTransaction(DataDatabaseType.World);
        var rows = sets.Select((set, index) => new
        {
            CreatureID = entry, ID = next + (uint)index, ItemID1 = set.MainHand, ItemID2 = set.OffHand, ItemID3 = set.Ranged, __comment = comment
        }).ToList();
        foreach (var where in transaction.Table(Table).WhereRows(rows, "CreatureID", "ID"))
            where.Delete();
        transaction.Table(Table).BulkInsert(rows);
        if (forSpawns && SpawnsNameTheirSet)
            transaction.Table(DatabaseTable.WorldTable("creature"))
                .Where(row => row.Column<uint>("id") == entry)
                .Set("equipment_id", next)
                .Update(comment);
        return transaction.Close();
    }
}

/// <summary>`equipment_id` 0 of a spawn: it holds nothing.</summary>
[AutoRegister]
[SingleInstance]
[RequiresCore("TrinityMaster", "TrinityWrath", "Azeroth")]
internal class TrinityCreatureEquipmentProvider(IMySqlExecutor executor) : BaseTrinityCreatureEquipmentProvider(executor)
{
    public override bool SpawnsNameTheirSet => true;
}

/// <summary>`equipment_id` 0 of a spawn: it has the first set.</summary>
[AutoRegister]
[SingleInstance]
[RequiresCore("TrinityCata")]
internal class CataCreatureEquipmentProvider(IMySqlExecutor executor) : BaseTrinityCreatureEquipmentProvider(executor)
{
    public override bool SpawnsNameTheirSet => false;
}

/// <summary>Sets have ids of their own, templates of creatures point to them.</summary>
[AutoRegister]
[SingleInstance]
[RequiresCore("CMaNGOS-TBC", "CMaNGOS-Classic", "CMaNGOS-WoTLK")]
internal class MangosCreatureEquipmentProvider : ICreatureEquipmentProvider
{
    private static readonly DatabaseTable Table = DatabaseTable.WorldTable("creature_equip_template");

    private readonly IMySqlExecutor executor;

    public MangosCreatureEquipmentProvider(IMySqlExecutor executor)
    {
        this.executor = executor;
    }

    public bool HasManySets => false;
    public bool SpawnsNameTheirSet => false;

    public async Task<IReadOnlyList<(uint Id, EquipmentItems Items)>> GetSets(uint entry)
    {
        var rows = await executor.ExecuteSelectSql("SELECT `e`.`entry`, `e`.`equipentry1`, `e`.`equipentry2`, `e`.`equipentry3` FROM `creature_template` AS `t` " +
                                                   $"INNER JOIN `creature_equip_template` AS `e` ON `e`.`entry` = `t`.`EquipmentTemplateId` WHERE `t`.`Entry` = {entry}");
        return rows.Select(row => (Convert.ToUInt32(rows.Value(row, 0)),
            new EquipmentItems(Convert.ToUInt32(rows.Value(row, 1)), Convert.ToUInt32(rows.Value(row, 2)), Convert.ToUInt32(rows.Value(row, 3))))).ToList();
    }

    public async Task<IQuery> Add(uint entry, IReadOnlyList<EquipmentItems> sets, bool forSpawns, string? comment)
    {
        var set = sets[0];
        var transaction = Queries.BeginTransaction(DataDatabaseType.World);
        // the same set of another creature, else the entry of the creature as the id, else the next free one
        var id = await SelectId($"SELECT MIN(`entry`) FROM `creature_equip_template` WHERE `equipentry1` = {set.MainHand} AND `equipentry2` = {set.OffHand} AND `equipentry3` = {set.Ranged}");
        if (id == 0)
        {
            id = await SelectId($"SELECT `entry` FROM `creature_equip_template` WHERE `entry` = {entry}") == 0
                ? entry
                : await SelectId("SELECT MAX(`entry`) + 1 FROM `creature_equip_template`");
            transaction.Table(Table).Where(row => row.Column<uint>("entry") == id).Delete();
            transaction.Table(Table).Insert(new { entry = id, equipentry1 = set.MainHand, equipentry2 = set.OffHand, equipentry3 = set.Ranged, __comment = comment });
        }
        transaction.Table(DatabaseTable.WorldTable("creature_template"))
            .Where(row => row.Column<uint>("Entry") == entry)
            .Set("EquipmentTemplateId", id)
            .Update(comment);
        return transaction.Close();
    }

    private async Task<uint> SelectId(string query)
    {
        var rows = await executor.ExecuteSelectSql(query);
        return rows.Rows == 0 || rows.IsNull(0, 0) ? 0 : Convert.ToUInt32(rows.Value(0, 0));
    }
}
