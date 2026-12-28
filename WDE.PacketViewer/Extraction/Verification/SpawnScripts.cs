using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using WDE.Common.Database;

namespace WDE.PacketViewer.Extraction.Verification;

/// <summary>The scripts of single spawns. Such a spawn does not run the script of its entry.</summary>
internal static class SpawnScripts
{
    /// <summary>More are not read, they mostly do the same.</summary>
    private const int MostRead = 20;

    /// <returns>the guids of the spawns with a script of their own</returns>
    public static async Task<IReadOnlyList<uint>> Find(IDatabaseProvider database, uint entry)
    {
        var ofSpawns = (await database.GetSmartScriptEntriesByType(SmartScriptType.Creature)).Where(id => id < 0).ToHashSet();
        return ofSpawns.Count == 0 ? [] : [.. (await database.GetSpawnsOfCreatureAsync(entry)).Where(s => ofSpawns.Contains(-(int)s.Guid)).Select(s => s.Guid)];
    }

    /// <summary>Tells what of the missing things the script of a spawn does.</summary>
    /// <param name="database">with the scripts</param>
    /// <param name="checker">reads them</param>
    /// <param name="entry">of the creature</param>
    /// <param name="verification">of the script of the entry</param>
    public static async Task<CreatureVerification> Explain(IDatabaseProvider database, CreatureChecker checker, uint entry, CreatureVerification verification)
    {
        if (await Find(database, entry) is not { Count: > 0 } spawns)
            return verification;
        var scripts = new List<SpawnScript>();
        foreach (var guid in spawns.Take(MostRead))
            scripts.Add(new SpawnScript(guid, await checker.Read(entry, guid, ScriptDrafts.None)));
        return Explain(entry, spawns, scripts, verification);
    }

    /// <param name="Guid">of the spawn</param>
    /// <param name="Script">its own one</param>
    internal readonly record struct SpawnScript(uint Guid, ScriptedCreature Script)
    {
        public bool Does(MissingInScript missing) =>
            missing.Spell is { } spell && Script.AllCasts.Contains(spell) || missing.Text is { } text && Script.Says(text);
    }

    internal static CreatureVerification Explain(uint entry, IReadOnlyList<uint> spawns, IReadOnlyList<SpawnScript> scripts, CreatureVerification verification) => verification with
    {
        Missing = [.. verification.Missing.Select(missing => scripts.Where(s => s.Does(missing)).Select(s => s.Guid).ToList() is { Count: > 0 } guids
            ? missing with { InScriptsOfSpawns = guids } : missing)],
        Notes = [.. verification.Notes, $"{spawns.Count} spawns of {entry} have a script of their own and don't run this one ({spawns.First(ShownItems.InNote)}): " +
                                        "what is wrong or missing here can be of them, check them with spawnGuid"]
    };
}
