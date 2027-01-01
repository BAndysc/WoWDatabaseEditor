using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using WDE.Common.Database;
using WDE.PacketViewer.Extraction.Drafts.Models;
using WDE.PacketViewer.Extraction.Extractors;

namespace WDE.PacketViewer.Extraction.Drafts;

/// <summary>The texts of a creature: a line gets the group which has it already, or a new one.</summary>
internal sealed class SmartCreatureTexts
{
    private readonly uint entry;
    private readonly IReadOnlyList<ICreatureText> existing;
    private readonly SceneBroadcastTexts broadcastTexts;
    private readonly List<CreatureTextRow> added;
    /// <summary>Of each text, in the database or drafted. A random line can be heard with other variants, or alone.</summary>
    private readonly Dictionary<string, long> groups = new();
    private readonly Dictionary<long, long> nextIds = new();
    private long nextGroup;

    // the rows of the new texts go to added
    public SmartCreatureTexts(uint entry, IReadOnlyList<ICreatureText> existing, long nextGroup, SceneBroadcastTexts broadcastTexts, List<CreatureTextRow> added, long leaveFree = 0)
    {
        this.entry = entry;
        this.existing = existing;
        this.broadcastTexts = broadcastTexts;
        this.added = added;
        this.nextGroup = Math.Max(existing.Count > 0 ? existing.Max(t => t.GroupId) + 1 : 0, nextGroup) + leaveFree;
    }

    // known = the text of the database, null = the group is new
    public long GroupOf(SceneStep line, out ICreatureText? known)
    {
        var variants = line.Lines.ToList();
        var found = known = existing.FirstOrDefault(t => variants.Any(v => IsSame(t, v.Text)));
        var group = GroupOfAny(variants) ?? found?.GroupId ?? nextGroup++;
        // the texts of a group are said at random
        if (!nextIds.TryGetValue(group, out var nextId))
            nextId = existing.Where(t => t.GroupId == group).Select(t => t.Id + 1L).DefaultIfEmpty(0).Max();
        foreach (var variant in variants)
            if (groups.TryAdd(variant.Text, group) && !existing.Any(t => t.GroupId == group && IsSame(t, variant.Text)))
                added.Add(NewText(group, nextId++, variant));
        nextIds[group] = nextId;
        return group;
    }

    /// <summary>The database has the lines, one of which is said at random, in groups of their own: a script can only say one group.</summary>
    /// <param name="line">with the others</param>
    /// <param name="group">which the draft uses for all of them</param>
    /// <returns>the other groups which have one of them, mostly none</returns>
    public IReadOnlyList<byte> OtherGroupsOf(SceneStep line, long group) =>
        line.Others.Count == 0 ? [] : [.. existing.Where(t => t.GroupId != group && line.Texts.Any(text => IsSame(t, text))).Select(t => t.GroupId).Distinct().Order()];

    // (the text of the database can have a typo which the broadcast text does not have)
    private bool IsSame(ICreatureText text, string line) => SceneText.IsSameLine(text.Text, line) || text.BroadcastTextId != 0 && broadcastTexts.Of(line)?.Id == text.BroadcastTextId;

    private long? GroupOfAny(List<SpokenLine> variants)
    {
        foreach (var variant in variants)
            if (groups.TryGetValue(variant.Text, out var group))
                return group;
        return null;
    }

    private CreatureTextRow NewText(long group, long id, SpokenLine line) => new()
    {
        Entry = entry, Group = group, Id = id, Text = line.Text, Type = line.ChatType ?? (int)CreatureTextType.Say, Language = line.Language ?? 0, Emote = line.Emote,
        Sound = line.Voice, BroadcastTextId = broadcastTexts.Of(line.Text)?.Id ?? 0
    };

    /// <param name="database">which gets them</param>
    /// <param name="texts">the new ones</param>
    /// <param name="notes">for the reader of the draft</param>
    public static async Task<SniffScriptDraft> Insert(IDatabaseProvider database, List<CreatureTextRow> texts, List<string> notes)
    {
        await TellTranslated(database, texts, notes);
        notes.Add("Add the new texts before the scripts, the scripts use their groups. Drafts of several scenes would take the same free groups and signals: apply one before you draft the next one");
        if (texts.TrueForAll(t => t.BroadcastTextId == 0))
            notes.Add("BroadcastTextId is 0: none of the new lines was found in broadcast_text. Some cores have that table in the hotfix database, then the editor needs the connection to it (see the settings) and the draft has to be made again");
        return SniffScriptDraft.Insert(CreatureTextRow.Table, texts);
    }

    private static async Task TellTranslated(IDatabaseProvider database, List<CreatureTextRow> texts, List<string> notes)
    {
        foreach (var ofEntry in texts.Where(t => t.BroadcastTextId != 0).GroupBy(t => t.Entry))
            foreach (var known in await database.GetCreatureTextsByEntryAsync(ofEntry.Key))
                if (ofEntry.FirstOrDefault(t => MissingLines.CanBeTranslationOf(known, t.Text, (CreatureTextType)t.Type)) is { } right && (await database.GetBroadcastTextsByTextAsync(known.Text!)).Count == 0)
                    notes.Add(DraftQuestion.Of($"creature_text {ofEntry.Key} group {known.GroupId} has the line \"{SceneText.Shorten(right.Text)}\" already, but in other words: \"{SceneText.Shorten(known.Text!)}\". " +
                                               $"Apply the suggestion {MissingLineExtractor.CandidateKind}:{ofEntry.Key} first and make the draft again, else it has the line twice"));
    }
}
