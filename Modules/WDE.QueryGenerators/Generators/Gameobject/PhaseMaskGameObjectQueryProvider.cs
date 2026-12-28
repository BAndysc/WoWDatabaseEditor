using WDE.Common.Database;
using WDE.Module.Attributes;
using WDE.QueryGenerators.Base;
using WDE.QueryGenerators.Models;
using WDE.SqlQueryGenerator;

namespace WDE.QueryGenerators.Generators.Gameobject;

[AutoRegister]
[RequiresCore( "Azeroth", "TrinityWrath")]
internal class PhaseMaskGameObjectQueryProvider : BaseInsertQueryProvider<GameObjectSpawnModelEssentials>
{
    protected override object Convert(GameObjectSpawnModelEssentials t)
    {
        return new
        {
            guid = t.Guid,
            id = t.Entry,
            map = t.Map,
            spawnMask = t.SpawnMask,
            phaseMask = t.PhaseMask,
            position_x = t.X,
            position_y = t.Y,
            position_z = t.Z,
            orientation = t.O,
            spawntimesecs = (t.Respawn ?? GameObjectSpawnModelEssentials.DefaultRespawn).Min,
            state = t.State,
            rotation0 = t.Rotation0,
            rotation1 = t.Rotation1,
            rotation2 = t.Rotation2,
            rotation3 = t.Rotation3,
            animprogress = t.AnimProgress,
            t.__comment
        };
    }

    public override DatabaseTable TableName => DatabaseTable.WorldTable("gameobject");
}

[AutoRegister]
[RequiresCore("CMaNGOS-WoTLK")]
internal class CmangosWrathGameObjectQueryProvider : BaseInsertQueryProvider<GameObjectSpawnModelEssentials>
{
    protected override object Convert(GameObjectSpawnModelEssentials t)
    {
        return new
        {
            guid = t.Guid,
            id = t.Entry,
            map = t.Map,
            spawnMask = t.SpawnMask,
            phaseMask = t.PhaseMask,
            position_x = t.X,
            position_y = t.Y,
            position_z = t.Z,
            orientation = t.O,
            spawntimesecsmin = (t.Respawn ?? GameObjectSpawnModelEssentials.DefaultRespawn).Min,
            spawntimesecsmax = (t.Respawn ?? GameObjectSpawnModelEssentials.DefaultRespawn).Max,
            rotation0 = t.Rotation0,
            rotation1 = t.Rotation1,
            rotation2 = t.Rotation2,
            rotation3 = t.Rotation3,
        };
    }

    public override DatabaseTable TableName => DatabaseTable.WorldTable("gameobject");
}