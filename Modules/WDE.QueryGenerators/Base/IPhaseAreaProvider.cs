using System.Collections.Generic;
using System.Threading.Tasks;
using WDE.Common.Database;
using WDE.Module.Attributes;
using WDE.QueryGenerators.Models;
using WDE.SqlQueryGenerator;

namespace WDE.QueryGenerators.Base;

/// <summary>Phases the player gets in an area when the conditions are met. Registered only for the cores which have them.</summary>
[NonUniqueProvider]
public interface IPhaseAreaProvider
{
    /// <summary>False: a condition can only ask about whole quests, not about one objective.</summary>
    bool HasObjectiveConditions { get; }

    /// <summary>The areas each of the phases has already.</summary>
    Task<IReadOnlyDictionary<uint, List<uint>>> GetAreas(IReadOnlyCollection<uint> phases);

    Task<IReadOnlyList<IConditionLine>> GetConditions(uint phase);

    /// <summary>All of the world, to tell which phases a player has.</summary>
    Task<IReadOnlyList<PhaseRule>> GetRules();

    /// <summary>Writes the area and replaces the conditions which the phase has only in this area.</summary>
    IQuery Insert(PhaseAreaUpdate update);
}
