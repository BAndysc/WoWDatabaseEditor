using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using WDE.Common.Database;
using WDE.PacketViewer.Extraction.Drafts;
using WDE.PacketViewer.Extraction.Drafts.Models;

namespace WDE.PacketViewer.Extraction.Verification;

/// <summary>One of the texts of a creature.</summary>
/// <param name="Text">as the players see it</param>
/// <param name="Emote">which the server plays with it, 0 = none</param>
/// <param name="Type">how it is said, null = the database has no valid type</param>
public readonly record struct SmartLine(string Text, uint Emote, CreatureTextType? Type);

public static class SmartTexts
{
    /// <summary>The texts of the creature by their groups, with the ones which a draft adds.</summary>
    public static async Task<ILookup<long, string>> Of(IDatabaseProvider database, uint entry, ScriptDrafts drafts) =>
        (await LinesOf(database, entry, drafts)).SelectMany(group => group, (group, line) => (group.Key, line.Text)).ToLookup(t => t.Key, t => t.Text);

    /// <inheritdoc cref="Of"/>
    public static async Task<ILookup<long, SmartLine>> LinesOf(IDatabaseProvider database, uint entry, ScriptDrafts drafts)
    {
        var lines = new List<(long Group, SmartLine Line)>();
        foreach (var text in await database.GetCreatureTextsByEntryAsync(entry))
        {
            Add(text.GroupId, text.Text, text.Emote, text.Type);
            // the players see this one, the other can have a typo
            if (text.BroadcastTextId != 0 && await database.GetBroadcastTextByIdAsync(text.BroadcastTextId) is { } broadcast)
                foreach (var said in new[] { broadcast.Text, broadcast.Text1 })
                    if (!string.IsNullOrEmpty(said) && !SceneText.Same(text.Text, said))
                        Add(text.GroupId, said, text.Emote, text.Type);
        }
        foreach (var row in drafts.RowsOf<CreatureTextRow>(CreatureTextRow.Table))
            if (row.Entry == entry)
                Add(row.Group, row.Text, (uint)row.Emote, (CreatureTextType)row.Type);
        return lines.ToLookup(l => l.Group, l => l.Line);

        void Add(long group, string? text, uint emote, CreatureTextType type)
        {
            if (!string.IsNullOrEmpty(text))
                lines.Add((group, new SmartLine(text, emote, Enum.IsDefined(type) ? type : null)));
        }
    }
}
