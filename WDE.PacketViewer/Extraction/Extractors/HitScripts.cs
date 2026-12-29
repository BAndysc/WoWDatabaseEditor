using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using WDE.Common.Database;
using WDE.Module.Attributes;
using WDE.PacketViewer.Extraction.Drafts.Models;

namespace WDE.PacketViewer.Extraction.Extractors;

/// <summary>The creatures whose scripts wait for the hit of a spell.</summary>
[NonUniqueProvider]
public interface IHitScriptsProvider
{
    /// <returns>their entries</returns>
    Task<IReadOnlySet<uint>> WaitingFor(uint spell);
}

[AutoRegister]
[SingleInstance]
[RequiresCore("TrinityMaster", "TrinityCata", "TrinityWrath", "Azeroth")]
internal class SmartHitScriptsProvider(IMySqlExecutor executor) : IHitScriptsProvider
{
    // (a script of a spawn has its guid, negative)
    public async Task<IReadOnlySet<uint>> WaitingFor(uint spell)
    {
        var ofCreature = $"`source_type` = {(int)SmartScriptType.Creature} AND `event_type` = {(int)SmartEventType.SpellHit} AND `event_param1` = {spell}";
        var rows = await executor.ExecuteSelectSql($"SELECT `entryorguid` FROM `smart_scripts` WHERE {ofCreature} AND `entryorguid` > 0 UNION " +
            $"SELECT `c`.`id` FROM `smart_scripts` JOIN `creature` AS `c` ON `c`.`guid` = -`entryorguid` WHERE {ofCreature} AND `entryorguid` < 0");
        return rows.Select(row => Convert.ToUInt32(rows.Value(row, 0))).ToHashSet();
    }
}

[AutoRegister]
[SingleInstance]
[RequiresCore("CMaNGOS-WoTLK", "CMaNGOS-TBC", "CMaNGOS-Classic")]
internal class MangosHitScriptsProvider(IMySqlExecutor executor) : IHitScriptsProvider
{
    public async Task<IReadOnlySet<uint>> WaitingFor(uint spell)
    {
        var rows = await executor.ExecuteSelectSql($"SELECT `creature_id` FROM `creature_ai_scripts` WHERE `event_type` = {(int)EventAiEventType.SpellHit} AND `event_param1` = {spell} AND `creature_id` > 0");
        return rows.Select(row => Convert.ToUInt32(rows.Value(row, 0))).ToHashSet();
    }
}
