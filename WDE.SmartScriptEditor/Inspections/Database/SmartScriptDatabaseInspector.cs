using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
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
    Task<IReadOnlyList<IInspectionResult>> Inspect(SmartScript script);
}

[AutoRegister]
[SingleInstance]
public class SmartScriptDatabaseInspector : ISmartScriptDatabaseInspector
{
    private readonly IDatabaseProvider database;
    private readonly QuestsInspection quests;

    public SmartScriptDatabaseInspector(IDatabaseProvider database, IEnumerable<IQuestRelationProvider> questRelations)
    {
        this.database = database;
        quests = new QuestsInspection(database, questRelations.FirstOrDefault());
    }

    public async Task<IReadOnlyList<IInspectionResult>> Inspect(SmartScript script) =>
        database.IsConnected ? [.. await PathsInspection.Inspect(script, database), .. await quests.Inspect(script)] : [];
}
