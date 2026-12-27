using System.Linq;
using System.Threading.Tasks;
using WDE.Common.Database;
using WDE.PacketViewer.Extraction.Drafts.Models;

namespace WDE.PacketViewer.Extraction.Verification;

public static class SmartTexts
{
    /// <summary>The texts of the creature by their groups, with the ones which a draft adds.</summary>
    public static async Task<ILookup<long, string>> Of(IDatabaseProvider database, uint entry, ScriptDrafts drafts)
    {
        var known = (await database.GetCreatureTextsByEntryAsync(entry)).Select(t => (group: (long)t.GroupId, text: t.Text));
        var added = drafts.Of<CreatureTextsDraft>(ScriptTools.TableChange).Where(d => d.Rows != null).SelectMany(d => d.Rows).Where(r => r.Entry == entry)
            .Select(r => (group: r.Group, text: (string?)r.Text));
        return known.Concat(added).Where(t => !string.IsNullOrEmpty(t.text)).ToLookup(t => t.group, t => t.text!);
    }
}
