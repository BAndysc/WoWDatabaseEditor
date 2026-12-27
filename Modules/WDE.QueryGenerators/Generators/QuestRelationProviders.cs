using WDE.Common.Database;
using WDE.Module.Attributes;
using WDE.QueryGenerators.Base;
using WDE.SqlQueryGenerator;

namespace WDE.QueryGenerators.Generators;

internal abstract class BaseQuestRelationProvider : IQuestRelationProvider
{
    protected abstract string TableOf(bool starts);

    public IQuery Insert(bool starts, QuestRelationObjectType type, uint entry, uint quest)
    {
        var table = DatabaseTable.WorldTable((type == QuestRelationObjectType.GameObject ? "gameobject_" : "creature_") + TableOf(starts));
        var transaction = Queries.BeginTransaction(DataDatabaseType.World);
        transaction.Table(table).Where(row => row.Column<uint>("id") == entry && row.Column<uint>("quest") == quest).Delete();
        transaction.Table(table).Insert(new { id = entry, quest });
        return transaction.Close();
    }
}

[AutoRegister]
[SingleInstance]
[RequiresCore("TrinityWrath", "TrinityCata", "TrinityMaster", "Azeroth")]
internal class TrinityQuestRelationProvider : BaseQuestRelationProvider
{
    protected override string TableOf(bool starts) => starts ? "queststarter" : "questender";
}

[AutoRegister]
[SingleInstance]
[RequiresCore("CMaNGOS-WoTLK", "CMaNGOS-TBC", "CMaNGOS-Classic")]
internal class MangosQuestRelationProvider : BaseQuestRelationProvider
{
    protected override string TableOf(bool starts) => starts ? "questrelation" : "involvedrelation";
}
