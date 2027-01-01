using System.Collections.Generic;
using System.Threading.Tasks;
using WDE.Module.Attributes;
using WDE.SqlQueryGenerator;

namespace WDE.QueryGenerators.Base;

/// <summary>The spell which the core casts on the player when a quest is accepted.</summary>
[NonUniqueProvider]
public interface IQuestSpellProvider
{
    /// <returns>0 = none</returns>
    Task<uint> GetAcceptSpell(uint quest);
    /// <summary>A script waits for the accept of the quest and casts the spell.</summary>
    Task<bool> IsCastByScript(uint quest, uint spell);
    /// <summary>The quest gives an item, and the core casts the spell of it on whoever gets it.</summary>
    /// <returns>null = the database doesn't have the spells of the items</returns>
    Task<bool?> IsCastByStartItem(uint quest, uint spell);
    /// <summary>What the core casts when the quest is rewarded.</summary>
    Task<IReadOnlyCollection<uint>> GetRewardSpells(uint quest);
    IQuery SetAcceptSpell(uint quest, uint spell, string? comment);
}
