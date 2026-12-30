using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using WDE.Common.Database;

namespace WDE.PacketViewer.Extraction.Combat;

/// <summary>A spell with a script in the code of the core.</summary>
/// <param name="Spell">the spell</param>
/// <param name="Script">the name</param>
public readonly record struct CoreSpellScript(uint Spell, string Script);

/// <summary>Finds the answers to hits which the core gives already: the script of the spell which hits makes the creature do it.</summary>
internal static class CoreSpellScripts
{
    /// <summary>Takes these answers out of the records.</summary>
    /// <param name="records">of the creatures</param>
    /// <param name="database">with the names of the scripts</param>
    public static async Task TakeOut(IReadOnlyCollection<AmbientRecord> records, IDatabaseProvider database)
    {
        var scripts = new Dictionary<uint, string>();
        foreach (var spell in records.SelectMany(r => r.Answers.Values.Concat(r.AnswersToSeveral).Select(a => a.Reaction.To).Concat(r.EndsOfHits.Select(e => e.Hit))).Distinct())
            if ((await database.GetSpellScriptNames((int)spell)).FirstOrDefault() is { } script)
                scripts[spell] = script.ScriptName;
        if (scripts.Count > 0)
            foreach (var record in records)
                record.TakeOutAnswersOf(scripts);
    }
}
