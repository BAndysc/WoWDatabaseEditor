using WDE.Common.Database;
using WDE.Module.Attributes;
using WDE.SqlQueryGenerator;

namespace WDE.QueryGenerators.Base;

/// <summary>Who starts and who ends a quest. Registered only for the cores which have the tables.</summary>
[NonUniqueProvider]
public interface IQuestRelationProvider
{
    IQuery Insert(bool starts, QuestRelationObjectType type, uint entry, uint quest);
}
