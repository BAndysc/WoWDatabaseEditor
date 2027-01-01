using WDE.Common.Database;
using WDE.Module.Attributes;
using WDE.QueryGenerators.Base;
using WDE.QueryGenerators.Models;
using WDE.SqlQueryGenerator;

namespace WDE.QueryGenerators.Generators.Creature;

/// <summary>The names on a core.</summary>
internal readonly record struct CreatureTemplateColumns(string Entry, string Faction, string NpcFlags, string UnitFlags, string SpeedWalk, string SpeedRun, string Vehicle);

internal abstract class BaseCreatureTemplateUpdateProvider : IUpdateQueryProvider<CreatureTemplateUpdate>
{
    protected abstract CreatureTemplateColumns Columns { get; }

    public IQuery Update(CreatureTemplateUpdate diff)
    {
        var columns = Columns;
        var update = Queries.Table(TableName)
            .Where(row => row.Column<uint>(columns.Entry) == diff.Entry)
            .ToUpdateQuery();
        if (diff.Faction.HasValue)
            update = update.Set(columns.Faction, diff.Faction.Value);
        if (diff.AddNpcFlags.HasValue)
            update = update.SetOr(columns.NpcFlags, diff.AddNpcFlags.Value);
        if (diff.AddUnitFlags.HasValue)
            update = update.SetOr(columns.UnitFlags, (uint)diff.AddUnitFlags.Value);
        if (diff.RemoveUnitFlags.HasValue)
            update = update.SetAndNot(columns.UnitFlags, (uint)diff.RemoveUnitFlags.Value);
        if (diff.SpeedWalk.HasValue)
            update = update.Set(columns.SpeedWalk, diff.SpeedWalk.Value);
        if (diff.SpeedRun.HasValue)
            update = update.Set(columns.SpeedRun, diff.SpeedRun.Value);
        if (diff.VehicleId.HasValue)
            update = update.Set(columns.Vehicle, diff.VehicleId.Value);
        // (the same names on all cores)
        if (diff.KillCredit1.HasValue)
            update = update.Set("KillCredit1", diff.KillCredit1.Value);
        if (diff.KillCredit2.HasValue)
            update = update.Set("KillCredit2", diff.KillCredit2.Value);
        return update.Empty ? Queries.Empty(DataDatabaseType.World) : update.Update(diff.Comment);
    }

    public DatabaseTable TableName => DatabaseTable.WorldTable("creature_template");
}

[AutoRegister]
[SingleInstance]
[RequiresCore("TrinityMaster", "TrinityCata", "TrinityWrath", "Azeroth")]
internal class TrinityCreatureTemplateUpdateProvider : BaseCreatureTemplateUpdateProvider
{
    protected override CreatureTemplateColumns Columns => new("entry", "faction", "npcflag", "unit_flags", "speed_walk", "speed_run", "VehicleId");
}

[AutoRegister]
[SingleInstance]
[RequiresCore("CMaNGOS-TBC", "CMaNGOS-Classic", "CMaNGOS-WoTLK")]
internal class MangosCreatureTemplateUpdateProvider : BaseCreatureTemplateUpdateProvider
{
    protected override CreatureTemplateColumns Columns => new("Entry", "Faction", "NpcFlags", "UnitFlags", "SpeedWalk", "SpeedRun", "VehicleTemplateId");
}
