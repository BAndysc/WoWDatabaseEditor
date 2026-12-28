using WDE.Common.Database;
using WDE.Module.Attributes;
using WDE.QueryGenerators.Base;
using WDE.QueryGenerators.Models;
using WDE.SqlQueryGenerator;

namespace WDE.QueryGenerators.Generators.Gameobject;

[AutoRegister]
[RequiresCore("TrinityMaster")]
internal class MasterGameObjectQueryProvider : BaseInsertQueryProvider<GameObjectSpawnModelEssentials>
{
    protected override object Convert(GameObjectSpawnModelEssentials t)
    {
        return new
        {
            guid = t.Guid,
            id = t.Entry,
            map = t.Map,
            spawnDifficulties = t.Difficulties ?? SpawnColumns.NoDifficulty,
            phaseId = t.PhaseId.FirstOrDefault(),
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