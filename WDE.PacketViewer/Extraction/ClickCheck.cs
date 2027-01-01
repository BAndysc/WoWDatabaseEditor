using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using WDE.Common.Database;
using WDE.Module.Attributes;
using WDE.PacketViewer.Extraction.Extractors;
using WDE.QueryGenerators.Base;

namespace WDE.PacketViewer.Extraction;

/// <summary>Whether players can click a creature on the server. A script which waits for the click never runs otherwise.</summary>
[AutoRegister]
[SingleInstance]
public class ClickCheck(ICachedDatabaseProvider database, IEnumerable<ISpellClickProvider> spellClicks)
{
    private readonly ISpellClickProvider? spellClicks = spellClicks.FirstOrDefault();

    /// <returns>null = nothing is known which prevents it</returns>
    public async Task<string?> WhatIsMissing(uint entry)
    {
        if (spellClicks == null || database.GetCachedCreatureTemplate(entry) is not { } template)
            return null;
        var what = (await spellClicks.GetSpells(entry)).Count == 0 ? "the database has no spell for the click (npc_spellclick_spells), and without one the server ignores it"
            : LacksFlag(template) && spellClicks.LetClick(entry, null) != null ? "its template lacks the npc flag for clicks" : null;
        return what == null ? null : $"{template.Name} ({entry}) can't be clicked, so the scene never begins: {what}. See the suggestion {SpellClickExtractor.IdOf(entry)}";
    }

    /// <summary>What the server casts at the click.</summary>
    public async Task<IReadOnlyList<uint>> SpellsOf(uint entry) => spellClicks == null ? [] : [.. (await spellClicks.GetSpells(entry)).Select(s => s.Spell)];

    /// <summary>The server lets players click vehicles without the flag.</summary>
    public static bool LacksFlag(ICreatureTemplate template) => (template.NpcFlags & GameDefines.NpcFlags.SpellClick) == 0 && template.VehicleId == 0;
}
