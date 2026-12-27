using System.Collections.Generic;
using System.Linq;
using WDE.Common.Database;
using WDE.PacketViewer.Extraction.Drafts;
using WDE.PacketViewer.Extraction.Drafts.Models;
using WDE.PacketViewer.Mcp.SniffEvents;

namespace WDE.PacketViewer.Extraction.Verification;

/// <summary>New rows of creature_text against the lines of the sniff: the script only chooses the line, the row tells how it is said.</summary>
public static class DraftedTexts
{
    /// <param name="drafts">all drafts</param>
    /// <param name="events">of the sniffs</param>
    public static IEnumerable<DraftProblem> Check(ScriptDrafts drafts, IEnumerable<SniffEvent> events)
    {
        var rows = drafts.All.Index().Where(d => d.Item.Tool == ScriptTools.TableChange)
            .SelectMany(d => new ScriptDrafts([d.Item]).RowsOf<CreatureTextRow>(CreatureTextRow.Table).Select(row => (Draft: d.Index, Row: row))).ToList();
        if (rows.Count == 0)
            yield break;
        var entries = rows.Select(r => r.Row.Entry).ToHashSet();
        var lines = events.Where(e => e is { Type: SniffEventType.Chat, Text: not null, Entry: { } entry } && entries.Contains(entry)).ToLookup(e => e.Entry!.Value);
        foreach (var (draft, row) in rows)
            foreach (var problem in ProblemsOf(row, lines[row.Entry].Where(line => SceneText.Same(row.Text, line.Text)).ToList()))
                yield return new DraftProblem { Draft = draft, Tool = ScriptTools.TableChange, IsRejected = false, Message = $"creature_text {row.Entry} group {row.Group} id {row.Id}: {problem}" };
    }

    /// <summary>The same line can be said in several ways: one of them is enough.</summary>
    private static IEnumerable<string> ProblemsOf(CreatureTextRow row, IReadOnlyList<SniffEvent> said)
    {
        if (row.Probability <= 0)
            yield return "its probability is 0, so it is never chosen while the group has others";
        if (said.Count == 0)
            yield break;
        if (said.All(line => line.ChatType is { } type && type != row.Type))
            yield return $"it is a {(CreatureTextType)row.Type}, but a {(CreatureTextType)said[0].ChatType!} in the sniff (packet {said[0].Packet})";
        if (said.All(line => (uint)(line.Emote ?? 0) != row.Emote) && (row.Emote != 0 || said.All(line => line.Emote is > 0)))
            yield return $"its emote is {row.Emote}, but {said[0].Emote ?? 0} in the sniff (packet {said[0].Packet})";
        if (said.All(line => (line.Sound ?? 0) != row.Sound) && (row.Sound != 0 || said.All(line => line.Sound is > 0)))
            yield return $"its sound is {row.Sound}, but {said[0].Sound ?? 0} in the sniff (packet {said[0].Packet})";
    }
}
