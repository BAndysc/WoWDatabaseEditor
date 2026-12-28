using System.Collections.Generic;
using System.Linq;
using WDE.Common.Services;

namespace WDE.PacketViewer.Extraction.Combat;

/// <param name="Spell">of the fights</param>
/// <param name="Other">with the same name</param>
public readonly record struct SpellNamesake(uint Spell, uint Other);

/// <summary>Finds spells with the same name which a creature casts in different fights, never both in one.</summary>
internal static class SpellNamesakes
{
    /// <summary>With fewer fights of each it says nothing that no fight had both.</summary>
    private const int MinFights = 2;

    /// <param name="fights">of one entry</param>
    /// <param name="cast">the spells to look at</param>
    /// <param name="spells">for the names</param>
    public static IEnumerable<SpellNamesake> Find(IReadOnlyList<Fight> fights, IReadOnlyList<uint> cast, IDbcSpellService spells)
    {
        if (spells.SpellCount == 0)
            yield break;
        for (int i = 0; i < cast.Count; ++i)
            for (int j = i + 1; j < cast.Count; ++j)
                if (cast[i] != cast[j] && spells.GetName(cast[i]) == spells.GetName(cast[j]) && AreNeverTogether(fights, cast[i], cast[j]))
                    yield return new SpellNamesake(cast[i], cast[j]);
    }

    private static bool AreNeverTogether(IReadOnlyList<Fight> fights, uint one, uint other)
    {
        var (ofOne, ofOther) = (0, 0);
        foreach (var fight in fights)
        {
            var hasOne = fight.Casts.Exists(c => c.Spell == one);
            var hasOther = fight.Casts.Exists(c => c.Spell == other);
            if (hasOne && hasOther)
                return false;
            ofOne += hasOne ? 1 : 0;
            ofOther += hasOther ? 1 : 0;
        }
        return ofOne >= MinFights && ofOther >= MinFights;
    }
}
