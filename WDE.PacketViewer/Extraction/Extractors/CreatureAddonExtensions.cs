using System;
using System.Collections.Generic;
using WDE.Common.Database;

namespace WDE.PacketViewer.Extraction.Extractors;

internal static class CreatureAddonExtensions
{
    /// <summary>The spells of the auras which the creature always has.</summary>
    /// <param name="addon">null = it has none</param>
    public static HashSet<uint> AuraSpells(this IBaseCreatureAddon? addon) => AuraSpells(addon?.Auras);

    /// <param name="auras">as in the database, null = none</param>
    public static HashSet<uint> AuraSpells(string? auras)
    {
        var result = new HashSet<uint>();
        foreach (var aura in (auras ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
            if (uint.TryParse(aura, out var spell))
                result.Add(spell);
        return result;
    }
}
