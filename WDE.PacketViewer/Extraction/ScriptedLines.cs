using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using WDE.Common.Database;
using WDE.PacketViewer.Extraction.Drafts;
using WDE.PacketViewer.Mcp.SniffEvents;

namespace WDE.PacketViewer.Extraction;

/// <summary>What a creature says.</summary>
public readonly record struct LineOfCreature(uint Entry, string Text);

/// <summary>Finds the lines which a script of the database says already.</summary>
/// <param name="database">with the texts and the templates</param>
/// <param name="scriptUsage">knows the scripts of each text, null = the core has none: then the texts of the creature tell it</param>
/// <param name="linesOfOthers">what other scripts make a creature say, null = the core has none</param>
internal sealed class ScriptedLines(ICachedDatabaseProvider database, ISniffScriptUsageProvider? scriptUsage, ILinesOfOthersProvider? linesOfOthers)
{
    /// <returns>the ones which are scripted</returns>
    public async Task<IReadOnlySet<LineOfCreature>> Find(IReadOnlyCollection<LineOfCreature> lines)
    {
        var scripted = new HashSet<LineOfCreature>();
        if (lines.Count == 0)
            return scripted;
        if (scriptUsage != null)
        {
            var usages = await scriptUsage.FindTexts([.. lines.Select(l => l.Text).Distinct()]);
            scripted.UnionWith(lines.Where(l => usages.Of(l.Text) is { Scripts.Count: > 0 }));
            return scripted;
        }
        var emptyScripts = await EmptyScripts.Load(database);
        var ofOthers = linesOfOthers == null ? null : await linesOfOthers.Of([.. lines.Select(l => l.Entry).Distinct()]);
        foreach (var ofEntry in lines.GroupBy(l => l.Entry))
        {
            var texts = await database.GetCreatureTextsByEntryAsync(ofEntry.Key);
            var known = ofEntry.Select(line => (Line: line, Groups: texts.Where(t => SceneText.IsSameLine(t.Text, line.Text)).Select(t => (long)t.GroupId).ToHashSet())).Where(l => l.Groups.Count > 0).ToList();
            if (known.Count == 0)
                continue;
            if (database.GetCachedCreatureTemplate(ofEntry.Key) is { } template && (!string.IsNullOrEmpty(template.AIName) || !string.IsNullOrEmpty(template.ScriptName)) && !await emptyScripts.Has(template))
                scripted.UnionWith(known.Select(l => l.Line));
            else if (ofOthers != null)
                scripted.UnionWith(known.Where(l => ofOthers[ofEntry.Key].Any(other => l.Groups.Contains(other.Group))).Select(l => l.Line));
        }
        return scripted;
    }
}
