using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using WDE.Common.Database;
using WDE.Module.Attributes;
using WDE.QueryGenerators.Base;

namespace WDE.QueryGenerators.Generators.Gossips;

[AutoRegister]
[SingleInstance]
[RequiresCore("TrinityMaster", "TrinityCata")]
internal class CreatureGossipMenusProvider : ICreatureGossipMenusProvider
{
    private readonly IMySqlExecutor executor;

    public CreatureGossipMenusProvider(IMySqlExecutor executor)
    {
        this.executor = executor;
    }

    public async Task<IReadOnlyList<uint>> GetMenus(uint entry)
    {
        var rows = await executor.ExecuteSelectSql($"SELECT `MenuID` FROM `creature_template_gossip` WHERE `CreatureID` = {entry}");
        var result = new List<uint>(rows.Rows);
        foreach (var row in rows)
            result.Add(Convert.ToUInt32(rows.Value(row, 0)));
        return result;
    }
}
