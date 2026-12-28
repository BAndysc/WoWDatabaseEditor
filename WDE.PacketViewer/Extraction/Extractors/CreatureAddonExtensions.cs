using System;
using System.Collections.Generic;
using WDE.Common.Database;

namespace WDE.PacketViewer.Extraction.Extractors;

internal static class CreatureAddonExtensions
{
    /// <summary>The spells of the auras which the creature always has.</summary>
    /// <param name="addon">null = it has none</param>
    public static HashSet<uint> AuraSpells(this IBaseCreatureAddon? addon)
    {
        var result = new HashSet<uint>();
        foreach (var aura in (addon?.Auras ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
            if (uint.TryParse(aura, out var spell))
                result.Add(spell);
        return result;
    }
}
