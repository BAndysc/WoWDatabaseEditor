using WDE.Common.Database;
using WDE.Module.Attributes;
using WDE.QueryGenerators.Base;
using WDE.QueryGenerators.Models;
using WDE.SqlQueryGenerator;

namespace WDE.QueryGenerators.Generators.Creature;

internal abstract class BaseCreatureTemplateUpdateProvider : IUpdateQueryProvider<CreatureTemplateUpdate>
{
    protected abstract (string entry, string faction, string npcFlags, string speedWalk, string speedRun, string vehicle) Columns { get; }

    public IQuery Update(CreatureTemplateUpdate diff)
    {
        var columns = Columns;
        var update = Queries.Table(TableName)
            .Where(row => row.Column<uint>(columns.entry) == diff.Entry)
            .ToUpdateQuery();
        if (diff.Faction.HasValue)
            update = update.Set(columns.faction, diff.Faction.Value);
        if (diff.AddNpcFlags.HasValue)
            update = update.SetOr(columns.npcFlags, diff.AddNpcFlags.Value);
        if (diff.SpeedWalk.HasValue)
            update = update.Set(columns.speedWalk, diff.SpeedWalk.Value);
        if (diff.SpeedRun.HasValue)
            update = update.Set(columns.speedRun, diff.SpeedRun.Value);
        if (diff.VehicleId.HasValue)
            update = update.Set(columns.vehicle, diff.VehicleId.Value);
        return update.Empty ? Queries.Empty(DataDatabaseType.World) : update.Update(diff.Comment);
    }

    public DatabaseTable TableName => DatabaseTable.WorldTable("creature_template");
}

[AutoRegister]
[SingleInstance]
[RequiresCore("TrinityMaster", "TrinityCata", "TrinityWrath", "Azeroth")]
internal class TrinityCreatureTemplateUpdateProvider : BaseCreatureTemplateUpdateProvider
{
    protected override (string, string, string, string, string, string) Columns => ("entry", "faction", "npcflag", "speed_walk", "speed_run", "VehicleId");
}

[AutoRegister]
[SingleInstance]
[RequiresCore("CMaNGOS-TBC", "CMaNGOS-Classic", "CMaNGOS-WoTLK")]
internal class MangosCreatureTemplateUpdateProvider : BaseCreatureTemplateUpdateProvider
{
    protected override (string, string, string, string, string, string) Columns => ("Entry", "Faction", "NpcFlags", "SpeedWalk", "SpeedRun", "VehicleTemplateId");
}
