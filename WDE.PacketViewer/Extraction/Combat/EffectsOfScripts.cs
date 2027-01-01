using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using WDE.Common.Services;
using WDE.PacketViewer.Extraction.Extractors;

namespace WDE.PacketViewer.Extraction.Combat;

/// <summary>Finds the casts which a script of the server of the sniff made out of another spell, and which this core has no script for:
/// the spell of the creature does nothing here, its script has to cast the rest, too.</summary>
internal static class EffectsOfScripts
{
    /// <param name="record">what the creature cast</param>
    /// <param name="hasScript">the spell has one in this core</param>
    /// <param name="spells">of the client</param>
    /// <returns>the spells with their causes</returns>
    public static async Task<Dictionary<uint, uint>> Find(CombatRecord record, Func<uint, Task<bool>> hasScript, IDbcSpellService spells)
    {
        var result = new Dictionary<uint, uint>();
        // (a pet has effects of talents, too: only what does nothing alone needs the rest)
        foreach (var causes in record.Causes.GroupBy(c => c.Value, c => c.Key))
        {
            var lost = causes.Where(effect => spells.Exists(effect) && !spells.TriggeredSpells(causes.Key).Contains(effect) && !spells.GetSpellsOfScriptEffects(causes.Key).Contains(effect)).ToList();
            if (lost.Count > 0 && spells.HasEffectOfScript(causes.Key) && spells.DoesNothingAlone(causes.Key) && !await hasScript(causes.Key))
                foreach (var effect in lost)
                    result[effect] = causes.Key;
        }
        return result;
    }

    /// <summary>What comes of the spell, one after the other.</summary>
    public static List<uint> After(uint spell, IReadOnlyDictionary<uint, uint> lost)
    {
        var result = new List<uint>();
        Add(spell);
        return result;

        void Add(uint cause)
        {
            foreach (var (effect, by) in lost)
                if (by == cause && effect != spell && !result.Contains(effect))
                {
                    result.Add(effect);
                    Add(effect);
                }
        }
    }
}
