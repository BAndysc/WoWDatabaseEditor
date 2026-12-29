using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using WDE.Common.Database;
using WDE.Module.Attributes;
using WDE.QueryGenerators.Base;
using WDE.SqlQueryGenerator;

namespace WDE.QueryGenerators.Generators;

[AutoRegister]
[SingleInstance]
[RequiresCore("TrinityMaster", "TrinityCata", "TrinityWrath", "Azeroth")]
internal class TrinityVehicleAccessoryProvider : IVehicleAccessoryProvider
{
    private const uint RideVehicle = 46598;
    // TEMPSUMMON_MANUAL_DESPAWN: they go away together with their vehicle
    private const uint SummonType = 8;

    private readonly IMySqlExecutor executor;

    public TrinityVehicleAccessoryProvider(IMySqlExecutor executor)
    {
        this.executor = executor;
    }

    public async Task<IReadOnlyList<(int Seat, uint Rider)>> GetRiders(uint vehicle)
    {
        var rows = await executor.ExecuteSelectSql($"SELECT `seat_id`, `accessory_entry` FROM `vehicle_template_accessory` WHERE `entry` = {vehicle}");
        return rows.Select(row => (Convert.ToInt32(rows.Value(row, 0)), Convert.ToUInt32(rows.Value(row, 1)))).ToList();
    }

    public async Task<IReadOnlyList<VehicleAccessory>> GetAll()
    {
        var result = new List<VehicleAccessory>();
        foreach (var (table, column, ofSpawn) in new[] { ("vehicle_template_accessory", "entry", false), ("vehicle_accessory", "guid", true) })
        {
            var rows = await executor.ExecuteSelectSql($"SELECT `{column}`, `seat_id`, `accessory_entry` FROM `{table}`");
            foreach (var row in rows)
                result.Add(new VehicleAccessory(Convert.ToUInt32(rows.Value(row, 0)), ofSpawn, Convert.ToInt32(rows.Value(row, 1)), Convert.ToUInt32(rows.Value(row, 2))));
        }
        return result;
    }

    public async Task<IQuery> Add(uint vehicle, IReadOnlyList<(int Seat, uint Rider, string Comment)> riders)
    {
        var transaction = Queries.BeginTransaction(DataDatabaseType.World);
        transaction.Table(DatabaseTable.WorldTable("vehicle_template_accessory"))
            .Where(row => row.Column<uint>("entry") == vehicle)
            .WhereIn("seat_id", riders.Select(r => r.Seat))
            .Delete();
        transaction.Table(DatabaseTable.WorldTable("vehicle_template_accessory")).BulkInsert(riders.Select(r => new
        {
            entry = vehicle, accessory_entry = r.Rider, seat_id = r.Seat, minion = 1, description = r.Comment, summontype = SummonType, summontimer = 0
        }));
        // the core takes the spell with which they get on it from there, without one it skips them
        var spells = await executor.ExecuteSelectSql($"SELECT 1 FROM `npc_spellclick_spells` WHERE `npc_entry` = {vehicle} LIMIT 1");
        if (spells.Rows == 0)
        {
            var clicks = DatabaseTable.WorldTable("npc_spellclick_spells");
            transaction.Table(clicks).Where(row => row.Column<uint>("npc_entry") == vehicle && row.Column<uint>("spell_id") == RideVehicle).Delete();
            transaction.Table(clicks).Insert(new { npc_entry = vehicle, spell_id = RideVehicle, cast_flags = (uint)NpcSpellClickFlags.CasterClicker });
        }
        return transaction.Close();
    }
}

[AutoRegister]
[SingleInstance]
[RequiresCore("CMaNGOS-WoTLK")]
internal class MangosVehicleAccessoryProvider : IVehicleAccessoryProvider
{
    private readonly IMySqlExecutor executor;

    public MangosVehicleAccessoryProvider(IMySqlExecutor executor)
    {
        this.executor = executor;
    }

    public async Task<IReadOnlyList<(int Seat, uint Rider)>> GetRiders(uint vehicle)
    {
        var rows = await executor.ExecuteSelectSql($"SELECT `seat`, `accessory_entry` FROM `vehicle_accessory` WHERE `vehicle_entry` = {vehicle}");
        return rows.Select(row => (Convert.ToInt32(rows.Value(row, 0)), Convert.ToUInt32(rows.Value(row, 1)))).ToList();
    }

    public async Task<IReadOnlyList<VehicleAccessory>> GetAll()
    {
        var rows = await executor.ExecuteSelectSql("SELECT `vehicle_entry`, `seat`, `accessory_entry` FROM `vehicle_accessory`");
        return rows.Select(row => new VehicleAccessory(Convert.ToUInt32(rows.Value(row, 0)), false, Convert.ToInt32(rows.Value(row, 1)), Convert.ToUInt32(rows.Value(row, 2)))).ToList();
    }

    public Task<IQuery> Add(uint vehicle, IReadOnlyList<(int Seat, uint Rider, string Comment)> riders)
    {
        var transaction = Queries.BeginTransaction(DataDatabaseType.World);
        transaction.Table(DatabaseTable.WorldTable("vehicle_accessory"))
            .Where(row => row.Column<uint>("vehicle_entry") == vehicle)
            .WhereIn("seat", riders.Select(r => r.Seat))
            .Delete();
        transaction.Table(DatabaseTable.WorldTable("vehicle_accessory")).BulkInsert(riders.Select(r => new
        {
            vehicle_entry = vehicle, seat = r.Seat, accessory_entry = r.Rider, comment = r.Comment
        }));
        return Task.FromResult(transaction.Close());
    }
}
