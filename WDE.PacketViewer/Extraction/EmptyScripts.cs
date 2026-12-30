using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using WDE.Common.Database;
using WDE.PacketViewer.Extraction.Verification;

namespace WDE.PacketViewer.Extraction;

/// <summary>Creatures which have the AI of the scripts, but no script: they do nothing.</summary>
/// <param name="database">with the scripts</param>
/// <param name="ids">of all scripts of creatures: entries and negative guids</param>
internal sealed class EmptyScripts(IDatabaseProvider database, IReadOnlySet<int> ids)
{
    private const string SmartAi = "SmartAI";

    public static async Task<EmptyScripts> Load(IDatabaseProvider database) => new(database, (await database.GetSmartScriptEntriesByType(SmartScriptType.Creature)).ToHashSet());

    /// <returns>false also when the database can't tell it</returns>
    public async Task<bool> Has(ICreatureTemplate creature) =>
        creature.AIName == SmartAi && string.IsNullOrEmpty(creature.ScriptName) && ids.Count > 0 && !ids.Contains((int)creature.Entry) && (await SpawnScripts.Find(database, creature.Entry)).Count == 0;
}
