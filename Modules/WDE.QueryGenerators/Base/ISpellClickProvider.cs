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
    IQuery Add(uint entry, uint spell, NpcSpellClickFlags flags, string? comment);
}
