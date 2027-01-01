using System.Linq;
using WDE.PacketViewer.Extraction.Extractors;

namespace WDE.PacketViewer.Extraction.Verification;

/// <summary>Spells of the script which the creature cast only as the effect of others.</summary>
internal static class SpellEffects
{
    /// <param name="part">gets the result</param>
    /// <param name="spell">of the script</param>
    /// <param name="repeatMin">of the script, in milliseconds</param>
    /// <param name="isCauseSeen">another spell with the same name was cast: when the data does not tell the cause it is that one</param>
    /// <returns>false = the spell was no effect of another one, or was cast without it, too. Then nothing is told</returns>
    public static bool IsOnlyEffect(this CheckedPart part, uint spell, int repeatMin, bool isCauseSeen = false)
    {
        var comparison = part.Comparison;
        var fights = comparison.Fights;
        if (fights.AllCasts.Contains(spell) || !fights.TriggeredCasts.TryGet(spell, out var effects))
            return false;
        var cause = CauseOf(comparison, spell);
        var why = $"It was cast {effects.Count} times, but always as the effect of " +
                  $"{(cause is { } known ? comparison.Spells.Named(known) : "an aura or of another spell")}: that one belongs to the script";
        if (cause == null && isCauseSeen)
            return false;
        if (fights.LostEffects.TryGetValue(spell, out var lostBy) && comparison.Script.Casts.Exists(c => c.Spell == lostBy))
            part.Confirm($"In the sniff a script of the server makes it out of {comparison.Spells.Named(lostBy)}. This core has no script for that spell, so this one has to cast it", effects);
        // (newer clients gave many spells other effects)
        else if (cause is { } newer && fights.Spells.ContainsKey(newer) && comparison.Spells.CastsNothing(newer))
            part.StandsFor(newer, $"In the sniff it is the effect of {comparison.Spells.Named(newer)}, but in the client data of the core that one casts nothing: there this one has to stay", effects);
        else if (cause is { } right && fights.Spells.ContainsKey(right))
            part.Differ(why, effects, faults: ScriptFaults.Action | ScriptFaults.Target | (LastsLonger(right) ? ScriptFaults.Repeat : ScriptFaults.None), rightSpell: right);
        else
            part.NotSeen(why, effects);
        return true;

        // (the pauses of the script are the ones of the effects)
        bool LastsLonger(uint cause) => repeatMin > 0 && comparison.Spells.GetSpellDuration(cause)?.TotalMilliseconds > repeatMin;
    }

    /// <summary>The spell of the creature which makes it cast the other one, null = not known.</summary>
    private static uint? CauseOf(CreatureComparison comparison, uint effect)
    {
        if (comparison.Fights.Causes.TryGetValue(effect, out var known))
            return known;
        foreach (var spell in comparison.Fights.AllCasts.Spells)
            if (comparison.Spells.TriggeredSpells(spell).Contains(effect))
                return spell;
        return null;
    }
}
