using System.Collections.Generic;
using System.Linq;
using WDE.Common.Services;
using WDE.PacketViewer.Extraction.Extractors;

namespace WDE.PacketViewer.Extraction.Drafts;

/// <summary>Corrections which put another spell with the same name into a script.</summary>
internal static class SwappedSpells
{
    /// <summary>Later expansions gave the spells of many creatures new numbers: the sniff of a newer client shows them, and the old one can have been right for the core.</summary>
    /// <param name="before">what the script casts now</param>
    /// <param name="after">what the corrected one casts</param>
    /// <param name="spells">for the names</param>
    /// <param name="sniffs">with the client of each and the core</param>
    /// <returns>null = nothing is swapped, or no client was newer</returns>
    public static string? NoteOf(IReadOnlyCollection<uint> before, IReadOnlyCollection<uint> after, IDbcSpellService spells, IEnumerable<SniffAge> sniffs)
    {
        if (sniffs.FirstOrDefault(s => s.IsNewer) is not { IsNewer: true } newer)
            return null;
        var added = after.Except(before).Where(spells.Exists).ToList();
        var swapped = before.Except(after).Where(spells.Exists).Select(old => (Old: old, New: added.FindAll(spell => SpellNames.AreAlike(spells.GetName(old), spells.GetName(spell)))))
            .Where(s => s.New.Count > 0).Select(s => $"{spells.Named(s.Old)} by {string.Join(" or ", s.New.Select(spell => spells.Named(spell)))}").ToList();
        return swapped.Count == 0 ? null : DraftQuestion.Of($"The correction replaces {string.Join(", ", swapped)}. The sniff is of a {newer.Client}.x client and the core is {newer.Core}.x: " +
            "the creature can have got another spell in between. Compare both (damage, level, difficulty), and keep the old one when it fits the creature");
    }
}
