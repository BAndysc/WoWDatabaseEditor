using WDE.Common.Database;
using WDE.Module.Attributes;
using WDE.QueryGenerators.Base;
using WDE.QueryGenerators.Models;
using WDE.SqlQueryGenerator;

namespace WDE.QueryGenerators.Generators;

/// <param name="table">of the spawns</param>
internal abstract class BaseRespawnProvider<T>(string table) : IUpdateQueryProvider<T> where T : RespawnUpdate
{
    public DatabaseTable TableName => DatabaseTable.WorldTable(table);

    public IQuery Update(T diff)
    {
        var rows = diff.WholeMap is { } map
            ? Queries.Table(TableName).Where(row => row.Column<uint>("id") == diff.Entry && row.Column<int>("map") == map)
            : Queries.Table(TableName).WhereIn("guid", diff.Guids);
        return Set(rows, diff.Respawn).Update(diff.Comment);
    }

    protected virtual IUpdateQuery Set(IWhere rows, RespawnTime time) => rows.Set("spawntimesecs", time.Min);
}

[AutoRegister]
[SingleInstance]
[RequiresCore("TrinityMaster", "TrinityCata", "TrinityWrath", "Azeroth")]
internal class TrinityCreatureRespawnProvider() : BaseRespawnProvider<CreatureRespawnUpdate>("creature");

[AutoRegister]
[SingleInstance]
[RequiresCore("TrinityMaster", "TrinityCata", "TrinityWrath", "Azeroth")]
internal class TrinityGameObjectRespawnProvider() : BaseRespawnProvider<GameObjectRespawnUpdate>("gameobject");

/// <summary>Has the shortest and the longest time.</summary>
internal abstract class MangosRespawnProvider<T>(string table) : BaseRespawnProvider<T>(table) where T : RespawnUpdate
{
    protected override IUpdateQuery Set(IWhere rows, RespawnTime time) => rows.Set("spawntimesecsmin", time.Min).Set("spawntimesecsmax", time.Max);
}

[AutoRegister]
[SingleInstance]
[RequiresCore("CMaNGOS-WoTLK", "CMaNGOS-TBC", "CMaNGOS-Classic")]
internal class MangosCreatureRespawnProvider() : MangosRespawnProvider<CreatureRespawnUpdate>("creature");

[AutoRegister]
[SingleInstance]
[RequiresCore("CMaNGOS-WoTLK", "CMaNGOS-TBC", "CMaNGOS-Classic")]
internal class MangosGameObjectRespawnProvider() : MangosRespawnProvider<GameObjectRespawnUpdate>("gameobject");
