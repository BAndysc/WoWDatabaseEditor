using System.Collections.Generic;
using System.Threading.Tasks;
using WDE.Module.Attributes;
using WDE.SqlQueryGenerator;

namespace WDE.QueryGenerators.Base;

/// <summary>A button which a player gets with the control over a creature.</summary>
/// <param name="Entry">of the creature</param>
/// <param name="Slot">the first one is 0</param>
/// <param name="Spell">which it casts</param>
public readonly record struct CreatureBarSpell(uint Entry, int Slot, uint Spell);

/// <summary>The spells on the bars of creatures which players control, e.g. vehicles: every core keeps them somewhere else.</summary>
[NonUniqueProvider]
public interface ICreatureBarSpellProvider
{
    /// <summary>So many buttons a bar has at most.</summary>
    int Slots { get; }

    Task<IReadOnlyList<CreatureBarSpell>> GetSpells(IReadOnlyCollection<uint> entries);

    /// <summary>Fills slots which are empty in the database.</summary>
    /// <param name="spells">all of one creature</param>
    /// <param name="comment">of the query</param>
    IQuery Add(IReadOnlyList<CreatureBarSpell> spells, string comment);
}
