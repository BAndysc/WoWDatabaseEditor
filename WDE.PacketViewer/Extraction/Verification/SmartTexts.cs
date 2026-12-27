using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using WDE.Common.Database;
using WDE.PacketViewer.Extraction.Drafts;
using WDE.PacketViewer.Extraction.Drafts.Models;

namespace WDE.PacketViewer.Extraction.Verification;

public static class SmartTexts
{
    /// <summary>The texts of the creature by their groups, with the ones which a draft adds.</summary>
    public static async Task<ILookup<long, string>> Of(IDatabaseProvider database, uint entry, ScriptDrafts drafts)
    {
        var known = new List<(long group, string? text)>();
        foreach (var text in await database.GetCreatureTextsByEntryAsync(entry))
        {
            known.Add((text.GroupId, text.Text));
            // the players see this one, the other can have a typo
            if (text.BroadcastTextId != 0 && await database.GetBroadcastTextByIdAsync(text.BroadcastTextId) is { } broadcast)
                foreach (var said in new[] { broadcast.Text, broadcast.Text1 })
                    if (!string.IsNullOrEmpty(said) && !SceneText.Same(text.Text, said))
                        known.Add((text.GroupId, said));
        }
        var added = drafts.RowsOf<CreatureTextRow>(CreatureTextRow.Table).Where(r => r.Entry == entry)
            .Select(r => (group: r.Group, text: (string?)r.Text));
        return known.Concat(added).Where(t => !string.IsNullOrEmpty(t.text)).ToLookup(t => t.group, t => t.text!);
    }
}
