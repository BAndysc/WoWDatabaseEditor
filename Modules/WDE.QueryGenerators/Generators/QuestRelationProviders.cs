using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using WDE.Common.Database;
using WDE.Module.Attributes;
using WDE.QueryGenerators.Base;
using WDE.SqlQueryGenerator;

namespace WDE.QueryGenerators.Generators;

internal abstract class BaseQuestRelationProvider : IQuestRelationProvider
{
    protected abstract string TableOf(bool starts);

    public abstract Task<IReadOnlyList<GameEventQuest>> GetEventQuests();
    public abstract IQuery InsertStarter(ushort gameEvent, QuestRelationObjectType type, uint entry, uint quest);

    protected static string NameOf(QuestRelationObjectType type) => type == QuestRelationObjectType.GameObject ? "gameobject" : "creature";

    public IQuery Insert(bool starts, QuestRelationObjectType type, uint entry, uint quest)
    {
        var table = DatabaseTable.WorldTable($"{NameOf(type)}_{TableOf(starts)}");
        var transaction = Queries.BeginTransaction(DataDatabaseType.World);
        transaction.Table(table).Where(row => row.Column<uint>("id") == entry && row.Column<uint>("quest") == quest).Delete();
        transaction.Table(table).Insert(new { id = entry, quest });
        return transaction.Close();
    }
}

[AutoRegister]
[SingleInstance]
[RequiresCore("TrinityWrath", "TrinityCata", "TrinityMaster", "Azeroth")]
internal class TrinityQuestRelationProvider(IMySqlExecutor executor) : BaseQuestRelationProvider
{
    protected override string TableOf(bool starts) => starts ? "queststarter" : "questender";

    private static DatabaseTable EventTable(QuestRelationObjectType type) => DatabaseTable.WorldTable($"game_event_{NameOf(type)}_quest");

    public override async Task<IReadOnlyList<GameEventQuest>> GetEventQuests()
    {
        var result = new List<GameEventQuest>();
        foreach (var type in new[] { QuestRelationObjectType.Creature, QuestRelationObjectType.GameObject })
        {
            var rows = await executor.ExecuteSelectSql($"SELECT `eventEntry`, `quest`, `id` FROM `{EventTable(type).Table}`");
            result.AddRange(rows.Select(row => new GameEventQuest(System.Convert.ToUInt16(rows.Value(row, 0)),
                System.Convert.ToUInt32(rows.Value(row, 1)), type, System.Convert.ToUInt32(rows.Value(row, 2)))));
        }
        return result;
    }

    /// <summary>The core adds the starters itself when the event begins: they must not be in the usual table.</summary>
    public override IQuery InsertStarter(ushort gameEvent, QuestRelationObjectType type, uint entry, uint quest)
    {
        var table = EventTable(type);
        var transaction = Queries.BeginTransaction(DataDatabaseType.World);
        // the event is a part of the key of the gameobjects only
        if (type == QuestRelationObjectType.GameObject)
            transaction.Table(table).Where(row => row.Column<ushort>("eventEntry") == gameEvent && row.Column<uint>("id") == entry && row.Column<uint>("quest") == quest).Delete();
        else
            transaction.Table(table).Where(row => row.Column<uint>("id") == entry && row.Column<uint>("quest") == quest).Delete();
        transaction.Table(table).Insert(new { eventEntry = gameEvent, id = entry, quest });
        return transaction.Close();
    }
}

[AutoRegister]
[SingleInstance]
[RequiresCore("CMaNGOS-WoTLK", "CMaNGOS-TBC", "CMaNGOS-Classic")]
internal class MangosQuestRelationProvider(IMySqlExecutor executor) : BaseQuestRelationProvider
{
    private static readonly DatabaseTable EventTable = DatabaseTable.WorldTable("game_event_quest");

    protected override string TableOf(bool starts) => starts ? "questrelation" : "involvedrelation";

    public override async Task<IReadOnlyList<GameEventQuest>> GetEventQuests()
    {
        var rows = await executor.ExecuteSelectSql($"SELECT `event`, `quest` FROM `{EventTable.Table}`");
        return rows.Select(row => new GameEventQuest(System.Convert.ToUInt16(rows.Value(row, 0)), System.Convert.ToUInt32(rows.Value(row, 1)),
            QuestRelationObjectType.Creature, null)).ToList();
    }

    /// <summary>The quest is of the event, whoever starts it.</summary>
    public override IQuery InsertStarter(ushort gameEvent, QuestRelationObjectType type, uint entry, uint quest)
    {
        var transaction = Queries.BeginTransaction(DataDatabaseType.World);
        transaction.Add(Insert(true, type, entry, quest));
        transaction.Table(EventTable).Where(row => row.Column<uint>("quest") == quest && row.Column<ushort>("event") == gameEvent).Delete();
        transaction.Table(EventTable).Insert(new { quest, @event = gameEvent });
        return transaction.Close();
    }
}
