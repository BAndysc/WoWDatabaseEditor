using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using WDE.Common.CoreVersion;
using WDE.Common.Database;
using WDE.Common.Managers;
using WDE.Module.Attributes;
using WDE.QueryGenerators.Base;
using WDE.SmartScriptEditor.Models;

namespace WDE.SmartScriptEditor.Inspections.Database;

/// <summary>Compares a script with the database: what the other inspections can't know.</summary>
[UniqueProvider]
public interface ISmartScriptDatabaseInspector
{
    /// <param name="script">to check</param>
    /// <param name="newPaths">not in the database yet: path, its last point</param>
    Task<IReadOnlyList<IInspectionResult>> Inspect(SmartScript script, IReadOnlyDictionary<uint, uint>? newPaths = null);
}

[AutoRegister]
[SingleInstance]
public class SmartScriptDatabaseInspector : ISmartScriptDatabaseInspector
{
    private readonly IDatabaseProvider database;
    private readonly ICurrentCoreVersion currentCoreVersion;
    private readonly QuestsInspection quests;

    public SmartScriptDatabaseInspector(IDatabaseProvider database, IEnumerable<IQuestRelationProvider> questRelations, ICurrentCoreVersion currentCoreVersion)
    {
        this.database = database;
        this.currentCoreVersion = currentCoreVersion;
        quests = new QuestsInspection(database, questRelations.FirstOrDefault());
    }

    public async Task<IReadOnlyList<IInspectionResult>> Inspect(SmartScript script, IReadOnlyDictionary<uint, uint>? newPaths = null) =>
        database.IsConnected ? [.. await PathsInspection.Inspect(script, database, currentCoreVersion.Current.SmartScriptFeatures.PathTable, newPaths), .. await quests.Inspect(script)] : [];
}
