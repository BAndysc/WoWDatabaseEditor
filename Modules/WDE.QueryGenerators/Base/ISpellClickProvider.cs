using System.Collections.Generic;
using System.Threading.Tasks;
using WDE.Common.Database;
using WDE.Module.Attributes;
using WDE.SqlQueryGenerator;

namespace WDE.QueryGenerators.Base;

/// <summary>Spells which are cast when a creature is clicked. Registered only for the cores which have the table.</summary>
[NonUniqueProvider]
public interface ISpellClickProvider
{
    Task<IReadOnlyList<(uint Spell, NpcSpellClickFlags Flags)>> GetSpells(uint entry);
    /// <summary>Adds the spells, and lets the creature be clicked where its template has to say so.</summary>
    /// <param name="entry">of the creature</param>
    /// <param name="spells">which the click casts</param>
    /// <param name="comment">for the reader</param>
    IQuery Add(uint entry, IReadOnlyList<ClickedSpell> spells, string? comment);
    /// <summary>Lets a creature be clicked which has its spells already.</summary>
    /// <param name="entry">of the creature</param>
    /// <param name="comment">for the reader</param>
    /// <returns>null = the core does it for every creature with a spell</returns>
    IQuery? LetClick(uint entry, string? comment);
    /// <summary>Lets only players with the quest click a creature which has its spells already.</summary>
    /// <param name="entry">of the creature</param>
    /// <param name="quest">which they need</param>
    /// <param name="states">of the quest</param>
    /// <param name="comment">for the reader</param>
    /// <returns>null = it has no spells, or the database limits them already</returns>
    Task<IQuery?> Limit(uint entry, uint quest, QuestStates states, string? comment);
}

/// <summary>A spell which a click casts.</summary>
/// <param name="Spell">its id</param>
/// <param name="Flags">who casts it on whom</param>
/// <param name="WhileOnQuests">only for players who are on one of the quests, empty = for everybody</param>
/// <param name="States">of these quests</param>
public readonly record struct ClickedSpell(uint Spell, NpcSpellClickFlags Flags, IReadOnlyList<uint> WhileOnQuests, QuestStates States = QuestStates.Incomplete);
