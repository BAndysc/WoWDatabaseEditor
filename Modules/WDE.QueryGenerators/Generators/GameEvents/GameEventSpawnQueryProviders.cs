using WDE.Common.Database;
using WDE.Module.Attributes;
using WDE.QueryGenerators.Base;
using WDE.SqlQueryGenerator;

namespace WDE.QueryGenerators.Generators.GameEvents;

/// <summary>A spawn which is only there, or away, during a game event.</summary>
internal abstract class GameEventSpawnQueryProvider<T>(string table) : BaseInsertQueryProvider<T>, IDeleteQueryProvider<T>
{
    public override DatabaseTable TableName => DatabaseTable.WorldTable(table);

    protected abstract string EventColumn { get; }
    protected override string[] RowKey => ["guid", EventColumn];
    protected abstract short EventOf(T row);
    protected abstract uint GuidOf(T row);

    public IQuery Delete(T row)
    {
        var id = EventOf(row);
        var guid = GuidOf(row);
        return Queries.Table(TableName)
            .Where(r => r.Column<short>(EventColumn) == id && r.Column<uint>("guid") == guid)
            .Delete();
    }
}

internal abstract class GameEventCreatureQueryProvider() : GameEventSpawnQueryProvider<IGameEventCreature>("game_event_creature")
{
    protected override short EventOf(IGameEventCreature row) => row.Event;
    protected override uint GuidOf(IGameEventCreature row) => row.Guid;
}

internal abstract class GameEventGameObjectQueryProvider() : GameEventSpawnQueryProvider<IGameEventGameObject>("game_event_gameobject")
{
    protected override short EventOf(IGameEventGameObject row) => row.Event;
    protected override uint GuidOf(IGameEventGameObject row) => row.Guid;
}

[AutoRegister]
[RequiresCore("TrinityWrath", "TrinityCata", "TrinityMaster", "Azeroth")]
internal class TrinityGameEventCreatureQueryProvider : GameEventCreatureQueryProvider
{
    protected override string EventColumn => "eventEntry";
    protected override object Convert(IGameEventCreature row) => new { eventEntry = row.Event, guid = row.Guid };
}

[AutoRegister]
[RequiresCore("TrinityWrath", "TrinityCata", "TrinityMaster", "Azeroth")]
internal class TrinityGameEventGameObjectQueryProvider : GameEventGameObjectQueryProvider
{
    protected override string EventColumn => "eventEntry";
    protected override object Convert(IGameEventGameObject row) => new { eventEntry = row.Event, guid = row.Guid };
}

[AutoRegister]
[RequiresCore("CMaNGOS-WoTLK", "CMaNGOS-TBC", "CMaNGOS-Classic")]
internal class MangosGameEventCreatureQueryProvider : GameEventCreatureQueryProvider
{
    protected override string EventColumn => "event";
    protected override object Convert(IGameEventCreature row) => new { guid = row.Guid, @event = row.Event };
}

[AutoRegister]
[RequiresCore("CMaNGOS-WoTLK", "CMaNGOS-TBC", "CMaNGOS-Classic")]
internal class MangosGameEventGameObjectQueryProvider : GameEventGameObjectQueryProvider
{
    protected override string EventColumn => "event";
    protected override object Convert(IGameEventGameObject row) => new { guid = row.Guid, @event = row.Event };
}
