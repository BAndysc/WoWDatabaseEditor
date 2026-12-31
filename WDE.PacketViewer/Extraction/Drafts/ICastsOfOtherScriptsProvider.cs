using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using WDE.Common.Database;
using WDE.Common.Services;
using WDE.Module.Attributes;
using WDE.PacketViewer.Extraction.Drafts.Models;
using WDE.PacketViewer.Extraction.Extractors;

namespace WDE.PacketViewer.Extraction.Drafts;

/// <summary>A script which casts a spell, but is not the one of the entry.</summary>
/// <param name="Spell">which it casts</param>
/// <param name="Script">e.g. "timed list 2861700"</param>
/// <param name="Spawn">whose script it is, null = something else starts it</param>
/// <param name="IsSure">false = nobody can tell from the script alone which creature casts it</param>
public readonly record struct CastOfOther(uint Spell, string Script, uint? Spawn, bool IsSure = true);

/// <summary>The scripts beside the one of the entry: of its spawns, and of others which make it cast.</summary>
/// <param name="Spawns">with scripts of their own</param>
/// <param name="Casts">of the wanted spells</param>
public sealed record OtherScripts(IReadOnlySet<uint> Spawns, IReadOnlyList<CastOfOther> Casts)
{
    public static readonly OtherScripts None = new(new HashSet<uint>(), []);

    /// <summary>A spawn with a script of its own runs the one of the entry, too (EventAI). Else only its own one (SmartAI).</summary>
    public bool RunsBoth { get; init; }

    /// <summary>All of these are cast by such scripts already.</summary>
    /// <param name="spells">of a new script</param>
    /// <param name="creatures">so many cast them in the sniff</param>
    public bool Cast(IReadOnlyCollection<uint> spells, int creatures) => spells.Count > 0 && spells.All(spell => Casts.Where(c => c.Spell == spell && c.IsSure).ToList() is { Count: > 0 } casts &&
        (casts.Exists(c => c.Spawn == null) || casts.Select(c => c.Spawn).Distinct().Count() >= creatures));

    /// <param name="allSpawns">of the entry</param>
    /// <param name="names">of the spells</param>
    /// <returns>null = there is nothing to tell</returns>
    public string? Describe(int allSpawns, IDbcSpellService names)
    {
        var parts = new List<string>();
        foreach (var ofSpell in Casts.GroupBy(c => c.Spell))
            parts.Add($"{names.Named(ofSpell.Key)} is cast by {ofSpell.Select(c => c.Script).Distinct().ToList().First(ShownItems.InNote, s => s, ", ")} already" +
                      (ofSpell.Any(c => c.IsSure) ? "" : ", maybe by this creature"));
        if (Spawns.Count > 0)
            parts.Add($"{Spawns.Count} of the {allSpawns} spawns {(Spawns.Count == 1 ? "has a script of its" : "have scripts of their")} own ({Spawns.Order().ToList().First(ShownItems.InNote, guid => $"{guid}", ", ")}): the script of the entry {(RunsBoth ? "runs" : "never runs")} for {(Spawns.Count == 1 ? "it" : "them")}{(RunsBoth ? ", too" : $". What the sniff shows of {(Spawns.Count == 1 ? "that one" : "those")} is for {(Spawns.Count == 1 ? "its own script" : "their own scripts")}: check it with sniff_verify_creature and spawnGuid, and leave out of the draft what only {(Spawns.Count == 1 ? "it does" : "they do")}")}");
        return parts.Count == 0 ? null : string.Join(". ", parts) + (Casts.Count > 0 ? ". Correct the times there, if they differ, and add no second cast" : "");
    }
}

[NonUniqueProvider]
public interface ICastsOfOtherScriptsProvider
{
    /// <param name="entry">of the creature</param>
    /// <param name="spawns">the guids of all its spawns</param>
    /// <param name="spells">which are looked for</param>
    Task<OtherScripts> Of(uint entry, IReadOnlyCollection<uint> spawns, IReadOnlyCollection<uint> spells);
}

[AutoRegister]
[SingleInstance]
[RequiresCore("TrinityMaster", "TrinityCata", "TrinityWrath", "Azeroth")]
internal class SmartCastsOfOtherScriptsProvider(IMySqlExecutor executor) : ICastsOfOtherScriptsProvider
{
    /// <summary>The numbers of the timed lists of a creature begin with its entry.</summary>
    private const uint ListsOfEntry = 100;
    /// <summary>These name who casts.</summary>
    private static readonly string OnOthers = $"{(int)SmartActionType.SelfCast}, {(int)SmartActionType.CrossCast}";
    private static readonly string AllCasts = $"{(int)SmartActionType.Cast}, {OnOthers}, {(int)SmartActionType.InvokerCast}";

    public async Task<OtherScripts> Of(uint entry, IReadOnlyCollection<uint> spawns, IReadOnlyCollection<uint> spells)
    {
        var withScript = new HashSet<uint>();
        var ofSpawns = "0";
        if (spawns.Count > 0)
        {
            ofSpawns = $"`source_type` = {(int)SmartScriptType.Creature} AND `entryorguid` IN ({string.Join(", ", spawns.Select(guid => -(long)guid))})";
            var scripted = await executor.ExecuteSelectSql($"SELECT DISTINCT `entryorguid` FROM `smart_scripts` WHERE {ofSpawns}");
            foreach (var row in scripted)
                withScript.Add((uint)-Convert.ToInt64(scripted.Value(row, 0)));
        }
        if (spells.Count == 0)
            return new OtherScripts(withScript, []);
        var ofLists = $"`source_type` = {(int)SmartScriptType.TimedActionList} AND `entryorguid` BETWEEN {(long)entry * ListsOfEntry} AND {(long)entry * ListsOfEntry + ListsOfEntry - 1}";
        var rows = await executor.ExecuteSelectSql($"SELECT DISTINCT `action_param1`, `source_type`, `entryorguid`, ({ofSpawns}) OR ({ofLists}) FROM `smart_scripts` WHERE `action_param1` IN ({string.Join(", ", spells)}) AND " +
            $"(`action_type` IN ({AllCasts}) AND (({ofSpawns}) OR ({ofLists})) OR `action_type` IN ({OnOthers}) AND NOT (`source_type` = {(int)SmartScriptType.Creature} AND `entryorguid` = {entry}))");
        var casts = new List<CastOfOther>();
        foreach (var row in rows)
        {
            var (type, id) = ((SmartScriptType)Convert.ToInt32(rows.Value(row, 1)), Convert.ToInt64(rows.Value(row, 2)));
            uint? spawn = type == SmartScriptType.Creature && id < 0 ? (uint)-id : null;
            casts.Add(new CastOfOther(Convert.ToUInt32(rows.Value(row, 0)), spawn is { } guid ? $"the script of the spawn {guid}" : $"the script {type} {id}", spawn, Convert.ToInt32(rows.Value(row, 3)) != 0));
        }
        return new OtherScripts(withScript, casts);
    }
}

[AutoRegister]
[SingleInstance]
[RequiresCore("CMaNGOS-WoTLK", "CMaNGOS-TBC", "CMaNGOS-Classic")]
internal class MangosCastsOfOtherScriptsProvider(IMySqlExecutor executor) : ICastsOfOtherScriptsProvider
{
    /// <summary>In a row of EventAI.</summary>
    private const int Actions = 3;

    /// <summary>The dbscripts are known already (<see cref="Mcp.SniffEvents.ISniffScriptUsageProvider"/>).</summary>
    public async Task<OtherScripts> Of(uint entry, IReadOnlyCollection<uint> spawns, IReadOnlyCollection<uint> spells)
    {
        if (spawns.Count == 0)
            return OtherScripts.None;
        var casts = Enumerable.Range(1, Actions).ToList();
        var rows = await executor.ExecuteSelectSql($"SELECT `creature_id`, {string.Join(", ", casts.Select(i => $"`action{i}_type`, `action{i}_param1`"))} FROM `creature_ai_scripts` " +
            $"WHERE `creature_id` IN ({string.Join(", ", spawns.Select(guid => -(long)guid))})");
        var wanted = spells.ToHashSet();
        var (withScript, found) = (new HashSet<uint>(), new List<CastOfOther>());
        foreach (var row in rows)
        {
            var guid = (uint)-Convert.ToInt64(rows.Value(row, 0));
            withScript.Add(guid);
            foreach (var i in casts)
                if (Convert.ToInt32(rows.Value(row, 2 * i - 1)) == (int)EventAiActionType.Cast && Convert.ToInt64(rows.Value(row, 2 * i)) is > 0 and var spell && wanted.Contains((uint)spell))
                    found.Add(new CastOfOther((uint)spell, $"the script of the spawn {guid}", guid));
        }
        return new OtherScripts(withScript, [.. found.Distinct()]) { RunsBoth = true };
    }
}
