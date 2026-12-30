using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using WDE.Common.Database;
using WDE.Module.Attributes;
using WDE.QueryGenerators.Base;

namespace WDE.QueryGenerators.Generators;

internal abstract class BaseGameObjectStateProvider(IMySqlExecutor executor, string table, int noState) : IGameObjectStateProvider
{
    protected const int Open = 0, Closed = 1;

    public async Task<IReadOnlyList<GameObjectSpawnState>> GetStates(uint? guid)
    {
        var ofSpawn = guid is { } one ? $" AND `guid` = {one}" : "";
        var rows = await executor.ExecuteSelectSql($"SELECT `guid`, `state` FROM `{table}` WHERE `state` <> {noState}{ofSpawn}");
        return rows.Select(row => new GameObjectSpawnState(Convert.ToUInt32(rows.Value(row, 0)), Convert.ToInt32(rows.Value(row, 1)))).ToList();
    }

    public abstract int GetDefaultState(IGameObjectTemplate template);
}

/// <summary>Each spawn has its state, most are closed.</summary>
[AutoRegister]
[SingleInstance]
[RequiresCore("TrinityMaster", "TrinityCata", "TrinityWrath", "Azeroth")]
internal class TrinityGameObjectStateProvider(IMySqlExecutor executor) : BaseGameObjectStateProvider(executor, "gameobject", Closed)
{
    public override int GetDefaultState(IGameObjectTemplate template) => Closed;
}

/// <summary>Few spawns have a state, for the others the template tells whether they start open.</summary>
[AutoRegister]
[SingleInstance]
[RequiresCore("CMaNGOS-WoTLK", "CMaNGOS-TBC", "CMaNGOS-Classic")]
internal class MangosGameObjectStateProvider(IMySqlExecutor executor) : BaseGameObjectStateProvider(executor, "gameobject_addon", -1)
{
    public override int GetDefaultState(IGameObjectTemplate template)
    {
        var startsOpen = template.Type switch
        {
            GameobjectType.Door or GameobjectType.Button or GameobjectType.AuraGenerator => template[0] != 0,
            GameobjectType.Transport => template[1] != 0,
            _ => false
        };
        return startsOpen ? Open : Closed;
    }
}
