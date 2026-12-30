using System;
using System.Threading.Tasks;
using WDE.Module.Attributes;
using WDE.SqlQueryGenerator;

namespace WDE.QueryGenerators.Base;

/// <summary>What a player has done of a quest. The numbers are the ones of the masks in the conditions of Trinity.</summary>
[Flags]
public enum QuestStates
{
    NotTaken = 1,
    /// <summary>The objectives are done, the reward is not taken.</summary>
    Complete = 2,
    Incomplete = 8,
    Rewarded = 64,
    /// <summary>It is in the quest log.</summary>
    Taken = Incomplete | Complete
}

/// <param name="Query">which adds it</param>
/// <param name="NewRow">the number of a new row of the conditions which the query adds as well: a session can't keep it. null = there is none</param>
public readonly record struct GossipOptionCondition(IQuery Query, uint? NewRow = null);

/// <summary>The conditions which tell who sees an option of a gossip menu.</summary>
[NonUniqueProvider]
public interface IGossipOptionConditionProvider
{
    /// <param name="menu">of the option</param>
    /// <param name="option">its number in the menu</param>
    Task<bool> HasConditions(uint menu, uint option);

    /// <summary>Only players with the quest in one of the states see the option.</summary>
    /// <param name="menu">of the option</param>
    /// <param name="option">its number in the menu, it has no condition yet</param>
    /// <param name="quest">of the condition</param>
    /// <param name="states">in which the option is shown</param>
    /// <param name="comment">for the reader</param>
    /// <returns>null = one condition of the core can't tell it</returns>
    Task<GossipOptionCondition?> Add(uint menu, uint option, uint quest, QuestStates states, string? comment);
}
