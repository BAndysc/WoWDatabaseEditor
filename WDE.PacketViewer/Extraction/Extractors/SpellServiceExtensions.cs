using System.Collections.Generic;
using WDE.Common.Services;

namespace WDE.PacketViewer.Extraction.Extractors;

internal static class SpellServiceExtensions
{
    public static IEnumerable<uint> TriggeredSpells(this IDbcSpellService spells, uint spell)
    {
        if (!spells.Exists(spell))
            yield break;
        for (int i = 0, count = spells.GetSpellEffectsCount(spell); i < count; ++i)
            if (spells.GetSpellEffectTriggerSpell(spell, i) is var triggered && triggered != 0 && triggered != spell)
                yield return triggered;
    }
}
