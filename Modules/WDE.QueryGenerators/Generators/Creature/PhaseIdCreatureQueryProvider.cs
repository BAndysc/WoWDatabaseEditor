using WDE.Common.Database;
using WDE.Module.Attributes;
using WDE.QueryGenerators.Base;
using WDE.QueryGenerators.Models;
using WDE.SqlQueryGenerator;

namespace WDE.QueryGenerators.Generators.Creature;

[AutoRegister]
[RequiresCore("TrinityCata")]
internal class PhaseIdCreatureQueryProvider : BaseInsertQueryProvider<CreatureSpawnModelEssentials>
{
    protected override object Convert(CreatureSpawnModelEssentials t)
    {
        return new
        {
            guid = t.Guid,
            id = t.Entry,
            map = t.Map,
            spawnMask = t.SpawnMask,
            phaseMask = t.PhaseMask,
            phaseId = t.PhaseId.FirstOrDefault(),
            position_x = t.X,
            position_y = t.Y,
            position_z = t.Z,
            orientation = t.O,
            spawntimesecs = (t.Respawn ?? CreatureSpawnModelEssentials.DefaultRespawn).Min,
            wander_distance = t.WanderDistance,
            MovementType = (int)t.MovementType,
            equipment_id = t.EquipmentId,
            t.__comment
        };
    }

    public override DatabaseTable TableName => DatabaseTable.WorldTable("creature");
}