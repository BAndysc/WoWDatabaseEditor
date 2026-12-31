using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using WDE.Common.Database;
using WDE.Common.Services;
using WDE.Module.Attributes;
using WDE.PacketViewer.Extraction.Combat;
using WDE.PacketViewer.Extraction.Drafts.Models;

namespace WDE.PacketViewer.Extraction.Extractors;

/// <summary>The creatures whose scripts wait for the hit of a spell.</summary>
[NonUniqueProvider]
public interface IHitScriptsProvider
{
    /// <returns>their entries</returns>
    Task<IReadOnlySet<uint>> WaitingFor(uint spell);

    /// <summary>The spell itself has a script in the database, beside the ones of <see cref="IDatabaseProvider.GetSpellScriptNames"/>, or a gameobject waits for it.</summary>
    Task<bool> HasOwnScript(uint spell);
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

    public async Task<bool> HasOwnScript(uint spell) => (await executor.ExecuteSelectSql("SELECT 1 FROM `smart_scripts` WHERE " +
        $"`source_type` = {(int)SmartScriptType.GameObject} AND `event_type` = {(int)SmartEventType.SpellHit} AND `event_param1` = {spell} LIMIT 1")).Rows > 0;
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

    public async Task<bool> HasOwnScript(uint spell) =>
        (await executor.ExecuteSelectSql($"SELECT 1 FROM `spell_scripts` WHERE `Id` = {spell} UNION SELECT 1 FROM `{DbScriptTable.Spell.TableName()}` WHERE `id` = {spell}")).Rows > 0;
}

/// <summary>Tells which casts of a draft do nothing.</summary>
[AutoRegister]
[SingleInstance]
public class SpellsWithoutScript(IDatabaseProvider database, IDbcSpellService spells, IEnumerable<IHitScriptsProvider> providers)
{
    private readonly IHitScriptsProvider? hitScripts = providers.FirstOrDefault();

    /// <summary>One which doesn't depend on the creature which is hit.</summary>
    public async Task<bool> HasScript(uint spell) => (await database.GetSpellScriptNames((int)spell)).Count > 0 || hitScripts != null && await hitScripts.HasOwnScript(spell);

    /// <returns>the entries of the creatures whose scripts answer the hit</returns>
    public async Task<IReadOnlySet<uint>> WaitingFor(uint spell) => hitScripts == null ? new HashSet<uint>() : await hitScripts.WaitingFor(spell);

    /// <param name="casts">new ones</param>
    /// <param name="answers">of the creatures in the sniffs</param>
    /// <returns>null = all of them do something</returns>
    internal async Task<string?> NoteOf(IEnumerable<uint> casts, HitLineFinder answers)
    {
        var idle = new List<uint>();
        foreach (var spell in casts.Distinct().Where(s => spells.IsOnlyForScripts(s)))
            if (hitScripts != null && !await HasScript(spell) && (await WaitingFor(spell)).Count == 0)
                idle.Add(spell);
        if (idle.Count == 0)
            return null;
        var answering = idle.SelectMany(answers.GroupAnswering).Distinct().ToList();
        return answering.Count > 0 ? $"{spells.Named(idle)}: the database has no script which answers the hit, but in the sniff {string.Join(", ", answering)} speak when it hits them: they need the event for that hit (sniff_creature_draft of each of them)"
            : $"{spells.Named(idle)}: the spell itself only shows something, and the database has no script for it, nor a creature which answers the hit. The cast is right as it is: only when more should happen a script of the server is missing, or an event of who is hit (sniff_creature_draft of those tells if they answer it)";
    }
}
