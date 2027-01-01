using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using WDE.Common.Database;
using WDE.Common.Services;
using WDE.Module.Attributes;
using WDE.PacketViewer.Extraction.Combat;
using WDE.PacketViewer.Extraction.Drafts;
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

    /// <summary>The credits which scripts of the spells themselves give.</summary>
    Task<IReadOnlyList<ScriptedSpellCredit>> CreditsOf(IReadOnlyCollection<uint> spells);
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

    // (the scripts of spells give them in the source of the core)
    public Task<IReadOnlyList<ScriptedSpellCredit>> CreditsOf(IReadOnlyCollection<uint> spells) => Task.FromResult<IReadOnlyList<ScriptedSpellCredit>>([]);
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

    public async Task<IReadOnlyList<ScriptedSpellCredit>> CreditsOf(IReadOnlyCollection<uint> spells)
    {
        var rows = await executor.ExecuteSelectSql($"SELECT `id`, `datalong`, `delay` FROM `{DbScriptTable.Spell.TableName()}` WHERE `command` = {(int)DbScriptCommand.KillCredit} AND `id` IN ({string.Join(", ", spells)})");
        return [.. rows.Select(row => new ScriptedSpellCredit(Convert.ToUInt32(rows.Value(row, 0)), Convert.ToUInt32(rows.Value(row, 1)), Convert.ToInt32(rows.Value(row, 2))))];
    }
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
    /// <param name="record">the sniffs show more there: what came of the spells</param>
    /// <returns>null = all of them do something</returns>
    internal async Task<string?> NoteOf(IEnumerable<uint> casts, HitLineFinder answers, CombatRecord? record = null)
    {
        var lost = record == null ? [] : await EffectsOfScripts.Find(record, HasScript, spells);
        var more = casts.Distinct().Select(s => (Spell: s, Effects: EffectsOfScripts.After(s, lost))).Where(s => s.Effects.Count > 0).ToList();
        var ofIdle = await NoteOfIdle(casts.Except(more.Select(m => m.Spell)), answers);
        if (more.Count == 0)
            return ofIdle;
        var ofLost = DraftQuestion.Of(string.Join(". ", more.Select(m => $"{spells.Named(m.Spell)}: in the sniff a script of the server casts {spells.Named(m.Effects)} right after it, and this core has " +
            "no script for the spell: alone it does nothing here. Add these casts to the event, triggered and on the same target (packets: sniff_events)")));
        return ofIdle == null ? ofLost : $"{ofLost}. {ofIdle}";
    }

    private async Task<string?> NoteOfIdle(IEnumerable<uint> casts, HitLineFinder answers)
    {
        var idle = new List<uint>();
        foreach (var spell in casts.Where(s => spells.IsOnlyForScripts(s)))
            if (hitScripts != null && !await HasScript(spell) && (await WaitingFor(spell)).Count == 0)
                idle.Add(spell);
        if (idle.Count == 0)
            return null;
        var answering = idle.SelectMany(answers.GroupAnswering).Distinct().ToList();
        return answering.Count > 0 ? $"{spells.Named(idle)}: the database has no script which answers the hit, but in the sniff {string.Join(", ", answering)} speak when it hits them: they need the event for that hit (sniff_creature_draft of each of them)"
            : $"{spells.Named(idle)}: the spell itself only shows something, and the database has no script for it, nor a creature which answers the hit. The cast is right as it is: only when more should happen a script of the server is missing, or an event of who is hit (sniff_creature_draft of those tells if they answer it)";
    }
}
