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
    /// <summary>Adds the spell, and lets the creature be clicked where its template has to say so.</summary>
    /// <param name="entry">of the creature</param>
    /// <param name="spell">which the click casts</param>
    /// <param name="flags">who casts it on whom</param>
    /// <param name="whileOnQuest">only players who are on the quest can click it. null = everybody can</param>
    /// <param name="comment">for the reader</param>
    IQuery Add(uint entry, uint spell, NpcSpellClickFlags flags, uint? whileOnQuest, string? comment);
}
