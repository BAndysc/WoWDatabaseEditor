using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using WDE.Common.Database;
using WDE.Module.Attributes;
using WDE.QueryGenerators.Base;
using WDE.SqlQueryGenerator;

namespace WDE.QueryGenerators.Generators;

/// <summary>Sets of a creature are numbered from 1, summons have the first. `equipment_id` of a spawn is the number.</summary>
internal abstract class BaseTrinityCreatureEquipmentProvider : ICreatureEquipmentProvider
{
    private const uint FirstId = 1;
    /// <summary>`equipment_id` of a spawn with a random set</summary>
    private const int RandomId = -1;
    private static readonly DatabaseTable Table = DatabaseTable.WorldTable("creature_equip_template");
    private static readonly DatabaseTable Spawns = DatabaseTable.WorldTable("creature");

    private readonly IMySqlExecutor executor;

    protected BaseTrinityCreatureEquipmentProvider(IMySqlExecutor executor)
    {
        this.executor = executor;
    }

    public abstract EquipmentRules Rules { get; }

    public async Task<IReadOnlyList<EquipmentSet>> GetSets(uint entry)
    {
        var rows = await executor.ExecuteSelectSql($"SELECT `ID`, `ItemID1`, `ItemID2`, `ItemID3` FROM `creature_equip_template` WHERE `CreatureID` = {entry} ORDER BY `ID`");
        return rows.Select(row => new EquipmentSet(Convert.ToUInt32(rows.Value(row, 0)),
            new EquipmentItems(Convert.ToUInt32(rows.Value(row, 1)), Convert.ToUInt32(rows.Value(row, 2)), Convert.ToUInt32(rows.Value(row, 3))))).ToList();
    }

    public async Task<IReadOnlyList<SpawnEquipment>> GetOfSpawns(uint entry, IReadOnlyList<ICreature> spawns)
    {
        var sets = await GetSets(entry);
        var unnamed = Rules.SpawnsNameTheirSet ? default : sets.FirstOrDefault().Items;
        return spawns.Select(spawn => new SpawnEquipment(spawn.Guid, spawn.EquipmentId switch
        {
            < 0 => HeldSet.Random,
            0 => new HeldSet(unnamed),
            // the core leaves out a set which does not exist
            _ => new HeldSet(sets.FirstOrDefault(s => s.Id == spawn.EquipmentId).Items)
        })).ToList();
    }

    public async Task<IQuery> Change(EquipmentChange change)
    {
        var sets = (await GetSets(change.Entry)).ToList();
        var transaction = Queries.BeginTransaction(DataDatabaseType.World);
        if (change.CorrectFirst is { } right && sets.Count > 0)
        {
            var first = sets[0].Id;
            transaction.Table(Table).Where(row => row.Column<uint>("CreatureID") == change.Entry && row.Column<uint>("ID") == first)
                .Set("ItemID1", right.MainHand).Set("ItemID2", right.OffHand).Set("ItemID3", right.Ranged).Update(change.Comment);
            sets[0] = new EquipmentSet(first, right);
        }
        var added = change.NewSets.Except(sets.Select(s => s.Items)).ToList();
        if (added.Count > 0)
        {
            uint next = sets.Count == 0 ? FirstId : sets[^1].Id + 1;
            var rows = added.Select((set, index) => new
            {
                CreatureID = change.Entry, ID = next + (uint)index, ItemID1 = set.MainHand, ItemID2 = set.OffHand, ItemID3 = set.Ranged, __comment = change.Comment
            }).ToList();
            foreach (var where in transaction.Table(Table).WhereRows(rows, "CreatureID", "ID"))
                where.Delete();
            transaction.Table(Table).BulkInsert(rows);
            sets.AddRange(rows.Select((row, index) => new EquipmentSet(row.ID, added[index])));
        }

        int IdOf(HeldSet held) => held.Items is { } items ? (int)sets.First(s => s.Items == items).Id : RandomId;
        if (change.ForEntry is { } forEntry)
            transaction.Table(Spawns).Where(row => row.Column<uint>("id") == change.Entry).Set("equipment_id", IdOf(forEntry)).Update(change.Comment);
        foreach (var same in change.Spawns.GroupBy(s => IdOf(s.Held)).OrderBy(g => g.Key))
            transaction.Table(Spawns).WhereIn("guid", same.Select(s => s.Guid)).Set("equipment_id", same.Key).Update(change.Comment);
        return transaction.Close();
    }
}

/// <summary>`equipment_id` 0 of a spawn: it holds nothing.</summary>
[AutoRegister]
[SingleInstance]
[RequiresCore("TrinityMaster", "TrinityWrath", "Azeroth")]
internal class TrinityCreatureEquipmentProvider(IMySqlExecutor executor) : BaseTrinityCreatureEquipmentProvider(executor)
{
    public override EquipmentRules Rules => new(HasManySets: true, SpawnsNameTheirSet: true);
}

/// <summary>`equipment_id` 0 of a spawn: it has the first set.</summary>
[AutoRegister]
[SingleInstance]
[RequiresCore("TrinityCata")]
internal class CataCreatureEquipmentProvider(IMySqlExecutor executor) : BaseTrinityCreatureEquipmentProvider(executor)
{
    public override EquipmentRules Rules => new(HasManySets: true, SpawnsNameTheirSet: false);
}

/// <summary>Sets have ids of their own, templates of creatures point to them. A single spawn has another one with
/// `creature_spawn_data`.</summary>
[AutoRegister]
[SingleInstance]
[RequiresCore("CMaNGOS-TBC", "CMaNGOS-Classic", "CMaNGOS-WoTLK")]
internal class MangosCreatureEquipmentProvider : ICreatureEquipmentProvider
{
    /// <summary>Rows made for one creature have the ids entry * 100 + n. The next free id of the table would be the same
    /// for two suggestions which are applied together.</summary>
    private const uint IdsPerEntry = 100;
    /// <summary>`EquipmentId` of a row which leaves it as it is, 0 = holds nothing</summary>
    private const int SameAsTemplate = -1;
    /// <summary>All other columns with the value which changes nothing</summary>
    private const string OnlyEquipment = "`NpcFlags` = -1 AND `UnitFlags` = -1 AND `Faction` = 0 AND `ModelId` = 0 AND `CurHealth` = 0 AND `CurMana` = 0 " +
                                         "AND `SpawnFlags` = 0 AND `RelayId` = 0 AND `StringId` = 0";
    private static readonly DatabaseTable Table = DatabaseTable.WorldTable("creature_equip_template");
    private static readonly DatabaseTable SpawnData = DatabaseTable.WorldTable("creature_spawn_data");
    private static readonly DatabaseTable SpawnDataTemplate = DatabaseTable.WorldTable("creature_spawn_data_template");

    private readonly IMySqlExecutor executor;

    public MangosCreatureEquipmentProvider(IMySqlExecutor executor)
    {
        this.executor = executor;
    }

    public EquipmentRules Rules => new(HasManySets: false, SpawnsNameTheirSet: false);

    public async Task<IReadOnlyList<EquipmentSet>> GetSets(uint entry)
    {
        var rows = await executor.ExecuteSelectSql("SELECT `e`.`entry`, `e`.`equipentry1`, `e`.`equipentry2`, `e`.`equipentry3` FROM `creature_template` AS `t` " +
                                                   $"INNER JOIN `creature_equip_template` AS `e` ON `e`.`entry` = `t`.`EquipmentTemplateId` WHERE `t`.`Entry` = {entry}");
        return rows.Select(row => new EquipmentSet(Convert.ToUInt32(rows.Value(row, 0)), ItemsOf(rows, row, 1))).ToList();
    }

    public async Task<IReadOnlyList<SpawnEquipment>> GetOfSpawns(uint entry, IReadOnlyList<ICreature> spawns)
    {
        if (spawns.Count == 0)
            return [];
        var usual = new HeldSet((await GetSets(entry)).FirstOrDefault().Items);
        var rows = await executor.ExecuteSelectSql($"SELECT `d`.`Guid`, `t`.`EquipmentId`, {OnlyEquipment}, COALESCE(`e`.`equipentry1`, 0), COALESCE(`e`.`equipentry2`, 0), COALESCE(`e`.`equipentry3`, 0) " +
                                                   "FROM `creature_spawn_data` AS `d` INNER JOIN `creature_spawn_data_template` AS `t` ON `t`.`Entry` = `d`.`Id` " +
                                                   "LEFT JOIN `creature_equip_template` AS `e` ON `e`.`entry` = `t`.`EquipmentId` " +
                                                   $"WHERE `d`.`Guid` IN ({string.Join(", ", spawns.Select(s => s.Guid))})");
        var own = rows.ToDictionary(row => Convert.ToUInt32(rows.Value(row, 0)), row =>
        {
            bool isLocked = !Convert.ToBoolean(rows.Value(row, 2));
            return Convert.ToInt32(rows.Value(row, 1)) == SameAsTemplate
                ? new SpawnEquipment(0, usual, IsLocked: isLocked)
                : new SpawnEquipment(0, new HeldSet(ItemsOf(rows, row, 3)), IsOwn: true, isLocked);
        });
        return spawns.Select(spawn => own.TryGetValue(spawn.Guid, out var data) ? data with { Guid = spawn.Guid } : new SpawnEquipment(spawn.Guid, usual)).ToList();
    }

    public async Task<IQuery> Change(EquipmentChange change)
    {
        var transaction = Queries.BeginTransaction(DataDatabaseType.World);
        var ids = new Dictionary<EquipmentItems, uint>();
        foreach (var held in change.Spawns.Select(s => s.Held).Prepend(change.ForEntry ?? HeldSet.Random))
        {
            if (held.Items is { } items && !ids.ContainsKey(items))
                ids[items] = await FindOrAdd(transaction, change, items, ids.Values);
        }

        if (change.ForEntry?.Items is { } usual)
            transaction.Table(DatabaseTable.WorldTable("creature_template"))
                .Where(row => row.Column<uint>("Entry") == change.Entry)
                .Set("EquipmentTemplateId", ids[usual])
                .Update(change.Comment);

        var spawns = change.Spawns.Where(s => !s.Held.IsRandom).ToList();
        if (spawns.Count > 0)
            await ChangeSpawns(transaction, change, spawns, ids);
        return transaction.Close();
    }

    /// <summary>The same set of another creature, else the entry of the creature as the id, else the next one of the entry.</summary>
    private async Task<uint> FindOrAdd(IMultiQuery transaction, EquipmentChange change, EquipmentItems set, IReadOnlyCollection<uint> taken)
    {
        var id = await SelectId($"SELECT MIN(`entry`) FROM `creature_equip_template` WHERE `equipentry1` = {set.MainHand} AND `equipentry2` = {set.OffHand} AND `equipentry3` = {set.Ranged}");
        if (id != 0)
            return id;
        id = !taken.Contains(change.Entry) && await SelectId($"SELECT `entry` FROM `creature_equip_template` WHERE `entry` = {change.Entry}") == 0
            ? change.Entry
            : Math.Max(await LastIdOf(change.Entry, "creature_equip_template"), taken.Where(t => t / IdsPerEntry == change.Entry).DefaultIfEmpty().Max()) + 1;
        transaction.Table(Table).Where(row => row.Column<uint>("entry") == id).Delete();
        transaction.Table(Table).Insert(new { entry = id, equipentry1 = set.MainHand, equipentry2 = set.OffHand, equipentry3 = set.Ranged, __comment = change.Comment });
        return id;
    }

    private async Task ChangeSpawns(IMultiQuery transaction, EquipmentChange change, IReadOnlyList<SpawnEquipment> spawns, IReadOnlyDictionary<EquipmentItems, uint> ids)
    {
        uint next = await LastIdOf(change.Entry, "creature_spawn_data_template") + 1;
        var rows = new List<(uint Guid, uint Id)>();
        foreach (var same in spawns.GroupBy(s => ids[s.Held.Items!.Value]))
        {
            var equipment = same.Key;
            var id = await SelectId($"SELECT MIN(`Entry`) FROM `creature_spawn_data_template` WHERE `EquipmentId` = {equipment} AND {OnlyEquipment}");
            if (id == 0)
            {
                id = next++;
                transaction.Table(SpawnDataTemplate).Where(row => row.Column<uint>("Entry") == id).Delete();
                transaction.Table(SpawnDataTemplate).Insert(new
                {
                    Entry = id, NpcFlags = -1, UnitFlags = -1, Faction = 0, ModelId = 0, EquipmentId = equipment, CurHealth = 0, CurMana = 0,
                    SpawnFlags = 0, RelayId = 0, StringId = 0, Name = $"{change.Comment} ({change.Entry}) - EquipmentId {equipment}"
                });
            }
            rows.AddRange(same.Select(s => (s.Guid, id)));
        }
        transaction.Table(SpawnData).WhereIn("Guid", rows.Select(r => r.Guid)).Delete();
        transaction.Table(SpawnData).BulkInsert(rows.Select(r => new { r.Guid, r.Id, __comment = change.Comment }));
    }

    private async Task<uint> LastIdOf(uint entry, string table)
    {
        uint firstId = entry * IdsPerEntry;
        return Math.Max(firstId, await SelectId($"SELECT MAX(`Entry`) FROM `{table}` WHERE `Entry` BETWEEN {firstId} AND {firstId + IdsPerEntry - 1}"));
    }

    private static EquipmentItems ItemsOf(IDatabaseSelectResult rows, int row, int column) =>
        new(Convert.ToUInt32(rows.Value(row, column)), Convert.ToUInt32(rows.Value(row, column + 1)), Convert.ToUInt32(rows.Value(row, column + 2)));

    private async Task<uint> SelectId(string query)
    {
        var rows = await executor.ExecuteSelectSql(query);
        return rows.Rows == 0 || rows.IsNull(0, 0) ? 0 : Convert.ToUInt32(rows.Value(0, 0));
    }
}
