using System.Collections.Generic;
using System.Threading.Tasks;
using WDE.Common.Database;
using WDE.Module.Attributes;
using WDE.SqlQueryGenerator;

namespace WDE.QueryGenerators.Base;

/// <summary>Somebody starts the quest only while the game event is active.</summary>
/// <param name="Event">the game event</param>
/// <param name="Quest">the quest</param>
/// <param name="Type">of the starter</param>
/// <param name="Starter">null = everybody who starts it, they are in the tables of the starters as well</param>
public readonly record struct GameEventQuest(ushort Event, uint Quest, QuestRelationObjectType Type, uint? Starter);

/// <summary>Who starts and who ends a quest. Registered only for the cores which have the tables.</summary>
[NonUniqueProvider]
public interface IQuestRelationProvider
{
    IQuery Insert(bool starts, QuestRelationObjectType type, uint entry, uint quest);

    Task<IReadOnlyList<GameEventQuest>> GetEventQuests();
    /// <summary>The quest is offered only while the game event is active.</summary>
    IQuery InsertStarter(ushort gameEvent, QuestRelationObjectType type, uint entry, uint quest);
}
