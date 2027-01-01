using System;
using WDE.Common.Services;

namespace WDE.SqlInterpreter.Changes;

/// <summary>How long a creature lasts which only exists while a spell of the client summons it.</summary>
/// <param name="Spell">the one which summons it for the longest time</param>
/// <param name="Milliseconds">until the core takes it away</param>
public readonly record struct SummonTime(uint Spell, long Milliseconds)
{
    /// <returns>null = no spell summons the creature, or one does it without an end</returns>
    public static SummonTime? Find(IDbcSpellService spells, uint creature)
    {
        SummonTime? longest = null;
        for (int i = 0, count = spells.SpellCount; i < count; ++i)
        {
            var spell = spells.GetSpellId(i);
            if (!Summons(spells, spell, creature))
                continue;
            if (spells.GetSpellDuration(spell) is not { } duration || duration <= TimeSpan.Zero || duration == TimeSpan.MaxValue)
                return null;
            if (longest is not { } other || duration.TotalMilliseconds > other.Milliseconds)
                longest = new SummonTime(spell, (long)duration.TotalMilliseconds);
        }
        return longest;
    }

    private static bool Summons(IDbcSpellService spells, uint spell, uint creature)
    {
        for (int i = 0, count = spells.GetSpellEffectsCount(spell); i < count; ++i)
            if (spells.GetSpellEffectType(spell, i) == SpellEffectType.Summon && spells.GetSpellEffectMiscValueA(spell, i) == creature)
                return true;
        return false;
    }

    /// <summary>What is wrong with a timer of the creature which runs once, counted from the moment when it appears.</summary>
    /// <param name="creature">entry of the creature</param>
    /// <param name="minMs">the timer, at least</param>
    /// <param name="maxMs">the timer, at most</param>
    /// <param name="actsAtItsEnd">the core lets the creature act once more in the moment when its time is over</param>
    /// <returns>null = nothing</returns>
    public string? ProblemOf(uint creature, long minMs, long maxMs, bool actsAtItsEnd) => !IsTooLate(maxMs, actsAtItsEnd) ? null
        : $"The spell {Spell} summons the creature {creature} for {Milliseconds} ms, and the database has no spawn of it. What comes after {(minMs == maxMs ? $"{minMs}" : $"{minMs}-{maxMs}")} ms " +
          $"{(IsTooLate(minMs, actsAtItsEnd) ? "never happens" : "does not always happen")}: the core takes the creature away before";

    private bool IsTooLate(long ms, bool actsAtItsEnd) => actsAtItsEnd ? ms > Milliseconds : ms >= Milliseconds;
}
